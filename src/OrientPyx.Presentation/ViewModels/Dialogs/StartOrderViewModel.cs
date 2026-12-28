using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// «Аналіз старту»: shows who starts one right after the other from the same region, club or ДЮСШ
/// (<see cref="StartNeighbours"/>) — the rows and the groups where it happens are highlighted — and lets the user fix it by
/// re-ordering the start sequence within a group on one day. The list on the left picks the group; its members are listed ordered by start time (from the start protocol) and can be dragged to a new order.
/// The set of start minutes stays fixed — the time column is bound to the <em>row position</em>, so it never
/// moves while a competitor is dragged: position <c>i</c> always shows the <c>i</c>-th smallest start time,
/// and re-ordering just changes which competitor lands in each slot. On save each competitor is assigned the
/// time of its current slot. Callers <c>await</c> <see cref="Completion"/> for the resulting assignments
/// (empty list when nothing changed), or null on cancel.
/// </summary>
public sealed partial class StartOrderViewModel : ObservableObject
{
    private readonly TaskCompletionSource<IReadOnlyList<DrawStartAssignment>?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Every group's live (re-orderable) member list, kept in memory so switching the dropdown preserves the
    // user's edits until they save. Keyed by the group id.
    private readonly Dictionary<Guid, ObservableCollection<StartOrderMemberViewModel>> _membersByGroup = new();

    // Each group's fixed, sorted set of start minutes (only members that had a time contribute). Re-handed
    // out by position on every reorder — index i of this list is the time shown in row i.
    private readonly Dictionary<Guid, List<TimeSpan>> _timesByGroup = new();

    private readonly IUiPreferencesService _preferences;

    public StartOrderViewModel(ILocalizationService localization, StartOrderData data, IUiPreferencesService preferences)
    {
        Localization = localization;
        _preferences = preferences;

        FieldOptions = Enum.GetValues<StartNeighbourField>()
            .Select(f => new StartNeighbourOption(f, localization.Get("Participants.StartOrder.Highlight." + f)))
            .ToList();
        _selectedField = FieldOptions.FirstOrDefault(o => o.Value == preferences.StartAnalysisField) ?? FieldOptions[0];

        Groups = new ObservableCollection<StartOrderGroupOption>(
            data.Groups.Select(g => new StartOrderGroupOption(g.GroupId, g.Name)));

        foreach (var g in data.Groups)
        {
            var members = new ObservableCollection<StartOrderMemberViewModel>(
                g.Members.Select(m => new StartOrderMemberViewModel(m)));
            _membersByGroup[g.GroupId] = members;
            _timesByGroup[g.GroupId] = g.Members
                .Where(m => m.StartTime is not null)
                .Select(m => m.StartTime!.Value)
                .OrderBy(t => t)
                .ToList();
            ApplySlotTimes(g.GroupId);
        }

        _selectedGroup = Groups.Count > 0 ? Groups[0] : null;
        _members = SelectedGroup is not null ? _membersByGroup[SelectedGroup.GroupId] : [];
        AnalyseAll();

        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
        };
    }

    public ILocalizationService Localization { get; }

    public string Title => Localization.Get("Participants.StartOrder.Title");

    // ── Analysis

    /// <summary>«Не підсвічувати» / «За регіоном» / «За клубом» / «За ДЮСШ».</summary>
    public IReadOnlyList<StartNeighbourOption> FieldOptions { get; }

    /// <summary>What neighbours are compared by; remembered on this computer.</summary>
    [ObservableProperty]
    private StartNeighbourOption _selectedField;

    /// <summary>The result over the whole day: how many pairs in how many groups, or why there is nothing to compare.</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>True when neighbours were found (the summary is amber).</summary>
    [ObservableProperty]
    private bool _hasMatches;

    /// <summary>True when the starts were compared and no neighbours were found (the summary is green).</summary>
    [ObservableProperty]
    private bool _isClean;

    public bool HasSummary => SelectedField.Value != StartNeighbourField.None;

    partial void OnSelectedFieldChanged(StartNeighbourOption value)
    {
        _preferences.StartAnalysisField = value.Value;
        AnalyseAll();
        OnPropertyChanged(nameof(HasSummary));
    }

    private void AnalyseAll()
    {
        foreach (var group in Groups)
            Analyse(group);
        UpdateSummary();
    }

    // Marks the group's rows and counts its pairs, in the order shown now.
    private void Analyse(StartOrderGroupOption group)
    {
        var field = SelectedField.Value;
        var members = _membersByGroup[group.GroupId];
        var matches = StartNeighbours.MatchesPrevious(members.Select(m => m.Member).ToList(), _timesByGroup[group.GroupId], field);
        for (var i = 0; i < members.Count; i++)
            members[i].Mark(field, matches[i], i + 1 < members.Count && matches[i + 1]);
        group.MatchCount = matches.Count(m => m);
    }

    private void UpdateSummary()
    {
        var field = SelectedField.Value;
        var pairs = Groups.Sum(g => g.MatchCount);
        HasMatches = pairs > 0;
        IsClean = false;

        if (field == StartNeighbourField.None)
            Summary = string.Empty;
        else if (HasMatches)
            Summary = string.Format(CultureInfo.CurrentCulture, Localization.Get("Participants.StartOrder.Summary.Found"),
                pairs, Groups.Count(g => g.HasMatches), Groups.Count);
        else if (_timesByGroup.Values.All(t => t.Count == 0))
            Summary = Localization.Get("Participants.StartOrder.Summary.NoStarts");
        else if (_membersByGroup.Values.All(list => list.All(m => string.IsNullOrWhiteSpace(StartNeighbours.ValueOf(m.Member, field)))))
            Summary = string.Format(CultureInfo.CurrentCulture, Localization.Get("Participants.StartOrder.Summary.NoValues"),
                Localization.Get("Participants.Col." + field));
        else
        {
            IsClean = true;
            Summary = Localization.Get("Participants.StartOrder.Summary.Clean");
        }
    }

    /// <summary>The groups running on the day, in day-grid order.</summary>
    public ObservableCollection<StartOrderGroupOption> Groups { get; }

    /// <summary>The chosen group; switching it swaps the shown member list (edits are preserved).</summary>
    [ObservableProperty]
    private StartOrderGroupOption? _selectedGroup;

    /// <summary>The selected group's members, in the current (draggable) order.</summary>
    [ObservableProperty]
    private ObservableCollection<StartOrderMemberViewModel> _members;

    partial void OnSelectedGroupChanged(StartOrderGroupOption? value)
    {
        Members = value is not null && _membersByGroup.TryGetValue(value.GroupId, out var list)
            ? list
            : [];
    }

    /// <summary>Completes with the reassignments on save (empty when nothing changed), or null on cancel/close.</summary>
    public Task<IReadOnlyList<DrawStartAssignment>?> Completion => _completion.Task;

    // ── Drag state (mirrors the Draw page's insertion-line preview)

    private StartOrderMemberViewModel? _draggingItem;

    /// <summary>Marks a row as being dragged so the view fades it.</summary>
    public void BeginDrag(StartOrderMemberViewModel item)
    {
        _draggingItem = item;
        item.IsDragging = true;
    }

    /// <summary>Clears the drag state (fade off, any insertion line off).</summary>
    public void EndDrag()
    {
        if (_draggingItem is not null)
            _draggingItem.IsDragging = false;
        _draggingItem = null;
        ClearDropIndicator();
    }

    /// <summary>
    /// Shows the insertion line at <paramref name="index"/> (the slot a drop would land in): before the item
    /// at that index, or at the end when <paramref name="index"/> equals the count. A no-op indicator is fine.
    /// </summary>
    public void SetDropIndicator(int index)
    {
        for (var i = 0; i < Members.Count; i++)
            Members[i].ShowDropLineBefore = i == index;
        ShowDropLineAtEnd = index >= Members.Count;
    }

    /// <summary>Hides every insertion line.</summary>
    public void ClearDropIndicator()
    {
        foreach (var m in Members)
            m.ShowDropLineBefore = false;
        ShowDropLineAtEnd = false;
    }

    /// <summary>True when a drop would land at the very end of the current list.</summary>
    [ObservableProperty]
    private bool _showDropLineAtEnd;

    /// <summary>Moves the dragged member to a new index within the current group's list, then re-hands out the
    /// fixed times by position so the time column stays put, and compares the neighbours again.</summary>
    public void MoveTo(StartOrderMemberViewModel dragged, int targetIndex)
    {
        var from = Members.IndexOf(dragged);
        if (from < 0)
            return;

        // Adjust the target when removing an earlier item shifts everything down by one.
        if (targetIndex > from)
            targetIndex--;
        targetIndex = Math.Clamp(targetIndex, 0, Members.Count - 1);
        if (targetIndex != from)
            Members.Move(from, targetIndex);

        if (SelectedGroup is null)
            return;
        ApplySlotTimes(SelectedGroup.GroupId);
        Analyse(SelectedGroup);
        UpdateSummary();
    }

    // Re-hands out the group's fixed sorted times by position: row i shows time i (or "—" when there are
    // fewer times than members). The times don't move — only which competitor sits in each slot does.
    private void ApplySlotTimes(Guid groupId)
    {
        var members = _membersByGroup[groupId];
        var times = _timesByGroup[groupId];
        for (var i = 0; i < members.Count; i++)
            members[i].SlotTime = i < times.Count ? times[i] : null;
    }

    // The current slot each competitor sits in decides its time (member i ← i-th smallest time). Only the
    // rows whose time actually changed from the original are written, so the batch stays minimal.
    [RelayCommand]
    private void Confirm()
    {
        var assignments = new List<DrawStartAssignment>();

        foreach (var (groupId, members) in _membersByGroup)
        {
            var times = _timesByGroup[groupId];
            for (var i = 0; i < members.Count && i < times.Count; i++)
            {
                var member = members[i];
                if (member.OriginalStartTime != times[i])
                    assignments.Add(new DrawStartAssignment(member.LinkId, times[i], KeepGap: true));
            }
        }

        _completion.TrySetResult(assignments);
    }

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);
}

/// <summary>One choice of what neighbours are compared by.</summary>
public sealed record StartNeighbourOption(StartNeighbourField Value, string Label);

/// <summary>One group in the list on the left, with the number of matching pairs found in it.</summary>
public sealed partial class StartOrderGroupOption(Guid groupId, string name) : ObservableObject
{
    public Guid GroupId { get; } = groupId;

    public string Name { get; } = name;

    /// <summary>Pairs of neighbours sharing the compared field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMatches))]
    private int _matchCount;

    public bool HasMatches => MatchCount > 0;

    /// <summary>What typing in the list looks a group up by.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// One draggable member row in the start-order editor. It carries its <em>original</em> start time (used to
/// build the group's fixed set) and a <see cref="SlotTime"/> that reflects the time of the row's current
/// position — that slot time is what's shown, so the time column never moves while the competitor is dragged.
/// </summary>
public sealed partial class StartOrderMemberViewModel : ObservableObject
{
    public StartOrderMemberViewModel(StartOrderMember member)
    {
        Member = member;
        LinkId = member.LinkId;
        OriginalStartTime = member.StartTime;
        _slotTime = member.StartTime;
        Number = member.Number;
        FullName = member.FullName;
        RegionName = member.RegionName;
        ClubName = member.ClubName;
        DusshName = member.DusshName;
        var affiliation = string.Join(" · ",
            new[] { RegionName, ClubName, DusshName }.Where(v => !string.IsNullOrWhiteSpace(v)));
        Details = affiliation.Length > 0 ? $"{FullName}\n{affiliation}" : FullName;
    }

    public StartOrderMember Member { get; }

    public Guid LinkId { get; }

    /// <summary>The competitor's start time before any reorder (defines the group's fixed set of minutes).</summary>
    public TimeSpan? OriginalStartTime { get; }

    public string Number { get; }
    public string FullName { get; }
    public string RegionName { get; }
    public string ClubName { get; }
    public string DusshName { get; }

    /// <summary>The row's texts in full (its tooltip): a narrow window cuts the columns.</summary>
    public string Details { get; }

    // ── Analysis marks

    /// <summary>Shares the compared field with the row above: the gap between the two is tinted too, so each run of
    /// neighbours reads as one block and two runs in a row stay apart.</summary>
    [ObservableProperty]
    private bool _matchesPrevious;

    /// <summary>Shares the compared field with the row above or below.</summary>
    [ObservableProperty]
    private bool _isMatch;

    [ObservableProperty]
    private bool _isRegionMatch;

    [ObservableProperty]
    private bool _isClubMatch;

    [ObservableProperty]
    private bool _isDusshMatch;

    public void Mark(StartNeighbourField field, bool matchesPrevious, bool matchesNext)
    {
        MatchesPrevious = matchesPrevious;
        IsMatch = matchesPrevious || matchesNext;
        IsRegionMatch = IsMatch && field == StartNeighbourField.Region;
        IsClubMatch = IsMatch && field == StartNeighbourField.Club;
        IsDusshMatch = IsMatch && field == StartNeighbourField.Dussh;
    }

    /// <summary>The time of the row's current position — what the (fixed) time column shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SlotTimeText))]
    private TimeSpan? _slotTime;

    /// <summary>The slot time as "hh:mm:ss", or "—" when this row has no slot.</summary>
    public string SlotTimeText => SlotTime is { } t
        ? t.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
        : "—";

    /// <summary>True while this row is the one being dragged (used to fade it).</summary>
    [ObservableProperty]
    private bool _isDragging;

    /// <summary>True when the insertion line should be drawn immediately above this row.</summary>
    [ObservableProperty]
    private bool _showDropLineBefore;
}
