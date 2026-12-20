using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// «Зняті перегони» of the day: per group, the legs of its course(s), each with a checkbox — a ticked leg's time is left
/// out of the result (the controls stay required). Groups on the left, the selected group's legs on the right; «Так само
/// в інших групах» copies the selected group's ticks to every group with the same leg. Callers <c>await</c>
/// <see cref="Completion"/> for the changed groups (group id → its legs), or null on cancel. Opened from the read-out
/// page («Дистанція ▾»).
/// </summary>
public sealed partial class NeutralLegsViewModel : ObservableObject
{
    private readonly TaskCompletionSource<IReadOnlyDictionary<Guid, IReadOnlyList<NeutralLeg>>?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public NeutralLegsViewModel(ILocalizationService localization, IReadOnlyList<NeutralLegsGroup> groups)
    {
        Localization = localization;
        var start = localization.Get("NeutralLegs.StartMark");
        var finish = localization.Get("NeutralLegs.FinishMark");
        Groups = new ObservableCollection<NeutralLegsGroupItem>(
            groups.Select(g => new NeutralLegsGroupItem(g, start, finish, localization)));
        _selectedGroup = Groups.FirstOrDefault(g => g.RemovedCount > 0) ?? Groups.FirstOrDefault(g => g.HasLegs)
            ?? Groups.FirstOrDefault();
        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Hint));
            OnPropertyChanged(nameof(Empty));
        };
    }

    public ILocalizationService Localization { get; }

    public string Title => Localization.Get("NeutralLegs.Title");

    public string Hint => Localization.Get("NeutralLegs.Hint");

    /// <summary>Shown instead of the lists when the day has no groups.</summary>
    public string Empty => Localization.Get("NeutralLegs.Empty");

    public ObservableCollection<NeutralLegsGroupItem> Groups { get; }

    public bool HasGroups => Groups.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyToOtherGroupsCommand))]
    private NeutralLegsGroupItem? _selectedGroup;

    /// <summary>Completes with the groups whose legs changed (group id → every leg now taken out), or null on cancel.</summary>
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<NeutralLeg>>?> Completion => _completion.Task;

    /// <summary>Sets every other group's same legs (by codes) as the selected group has them ticked.</summary>
    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void CopyToOtherGroups()
    {
        if (SelectedGroup is not { } source)
            return;
        foreach (var group in Groups.Where(g => !ReferenceEquals(g, source)))
            foreach (var leg in source.Legs)
                group.SetRemoved(leg.From, leg.To, leg.IsRemoved);
    }

    private bool CanCopy() => SelectedGroup is { HasLegs: true, Legs.Count: > 0 };

    [RelayCommand]
    private void Confirm() =>
        _completion.TrySetResult(Groups.Where(g => g.IsChanged).ToDictionary(g => g.GroupId, g => g.RemovedLegs()));

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);
}

/// <summary>One group in the «Зняті перегони» window: its legs as checkboxes and a count of the ticked ones.</summary>
public sealed partial class NeutralLegsGroupItem : ObservableObject
{
    private readonly IReadOnlyList<NeutralLeg> _initial;

    public NeutralLegsGroupItem(NeutralLegsGroup group, string startMark, string finishMark, ILocalizationService localization)
    {
        GroupId = group.GroupId;
        Name = group.Name;
        HasLegs = group.HasLegs;
        _initial = group.Removed;

        var legs = group.Legs
            .Select(l => new NeutralLegItem(l.From, l.To,
                NeutralLegList.Describe(l, startMark, finishMark)
                    + (l.Variants.Count > 0 ? "   · " + string.Join(", ", l.Variants) : string.Empty),
                NeutralLegList.Contains(group.Removed, l.From, l.To)))
            .ToList();
        // A leg taken out earlier that the course no longer has: listed (ticked), so it can be cleared.
        foreach (var gone in group.Removed.Where(r => !group.Legs.Any(l => r.Is(l.From, l.To))))
            legs.Add(new NeutralLegItem(gone.From, gone.To,
                NeutralLegList.Describe(new CourseLeg(gone.From, gone.To, null, null, []), startMark, finishMark)
                    + "   · " + localization.Get("NeutralLegs.NotOnCourse"),
                true));
        Legs = new ObservableCollection<NeutralLegItem>(legs);
        foreach (var leg in Legs)
            leg.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(RemovedCount));
                OnPropertyChanged(nameof(RemovedBadge));
                OnPropertyChanged(nameof(HasRemoved));
            };

        Note = !HasLegs
            ? localization.Get("NeutralLegs.FreeOrder")
            : Legs.Count == 0 ? localization.Get("NeutralLegs.NoCourse") : string.Empty;
    }

    public Guid GroupId { get; }

    public string Name { get; }

    /// <summary>False for a free-order format (rogaine, score): no legs to take out.</summary>
    public bool HasLegs { get; }

    public ObservableCollection<NeutralLegItem> Legs { get; }

    /// <summary>Why the group has no legs to tick («вільний порядок», «немає дистанції»); blank when it has some.</summary>
    public string Note { get; }

    public bool HasNote => Note.Length > 0;

    public int RemovedCount => Legs.Count(l => l.IsRemoved);

    public bool HasRemoved => RemovedCount > 0;

    /// <summary>The count badge beside the name («2»), blank when none.</summary>
    public string RemovedBadge => RemovedCount > 0 ? RemovedCount.ToString() : string.Empty;

    /// <summary>Ticks / clears the leg from <paramref name="from"/> to <paramref name="to"/> when the group has it.</summary>
    public void SetRemoved(string from, string to, bool removed)
    {
        foreach (var leg in Legs.Where(l => new NeutralLeg(l.From, l.To).Is(from, to)))
            leg.IsRemoved = removed;
    }

    public IReadOnlyList<NeutralLeg> RemovedLegs() =>
        Legs.Where(l => l.IsRemoved).Select(l => new NeutralLeg(l.From, l.To)).ToList();

    /// <summary>True when the ticked legs differ from what the group had.</summary>
    public bool IsChanged
    {
        get
        {
            var now = RemovedLegs();
            return now.Count != _initial.Count || now.Any(l => !NeutralLegList.Contains(_initial, l.From, l.To));
        }
    }
}

/// <summary>One leg of a group's course: its text («3→4 (45→52)») and whether its time is taken out.</summary>
public sealed partial class NeutralLegItem : ObservableObject
{
    public NeutralLegItem(string from, string to, string label, bool isRemoved)
    {
        From = from;
        To = to;
        Label = label;
        _isRemoved = isRemoved;
    }

    public string From { get; }

    public string To { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool _isRemoved;
}
