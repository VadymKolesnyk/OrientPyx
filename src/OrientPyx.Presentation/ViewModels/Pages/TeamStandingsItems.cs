using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>A standing in the page's list: the settings object it edits and its name (re-raised on rename).</summary>
public sealed partial class TeamStandingItemViewModel : ObservableObject
{
    public TeamStandingItemViewModel(TeamStanding standing)
    {
        Standing = standing;
        _name = standing.Name;
    }

    public TeamStanding Standing { get; }

    [ObservableProperty]
    private string _name;
}

/// <summary>A group in the standing's checklist, with where it gives team results («естафета, день 2»).</summary>
public sealed partial class TeamStandingGroupItemViewModel : ObservableObject
{
    public TeamStandingGroupItemViewModel(Guid groupId, string name, string hint, bool included)
    {
        GroupId = groupId;
        Name = name;
        Hint = hint;
        _included = included;
    }

    public Guid GroupId { get; }

    public string Name { get; }

    public string Hint { get; }

    public bool HasHint => Hint.Length > 0;

    [ObservableProperty]
    private bool _included;
}

/// <summary>A day of the standing: counted or not, moved with the arrows (the documents' column order).</summary>
public sealed partial class TeamStandingDayItemViewModel : ObservableObject
{
    public TeamStandingDayItemViewModel(Guid dayId, int number, string label, bool counted)
    {
        DayId = dayId;
        Number = number;
        Label = label;
        _counted = counted;
    }

    public Guid DayId { get; }

    public int Number { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool _counted;
}

/// <summary>
/// A warning of the standing. One about a team over «Макс. учасників» carries the team (<see cref="TeamId"/>) and the
/// «поза конкурсом» tick — on by default: the team gets no place; off keeps it in the ranking
/// (<see cref="TeamStanding.OversizedInCompetition"/>).
/// </summary>
public sealed partial class TeamStandingWarningItemViewModel : ObservableObject
{
    public TeamStandingWarningItemViewModel(string text, string teamId, bool outOfCompetition)
    {
        Text = text;
        TeamId = teamId;
        _outOfCompetition = outOfCompetition;
    }

    public string Text { get; }

    /// <summary>The team's <see cref="TeamKey.Id"/>; blank for a warning without the tick.</summary>
    public string TeamId { get; }

    public bool HasToggle => TeamId.Length > 0;

    [ObservableProperty]
    private bool _outOfCompetition;
}

/// <summary>A dropdown choice with a localized caption that follows the language (the item templates bind this type).</summary>
public abstract class LocalizedChoice : ObservableObject
{
    private readonly ILocalizationService _localization;
    private readonly string _captionKey;

    protected LocalizedChoice(string captionKey, ILocalizationService localization)
    {
        _captionKey = captionKey;
        _localization = localization;
        _localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Caption));
    }

    public string Caption => _localization.Get(_captionKey);
}

/// <summary>A dropdown choice of an enum value.</summary>
public sealed class LocalizedChoice<T>(T value, string captionKey, ILocalizationService localization)
    : LocalizedChoice(captionKey, localization)
{
    public T Value { get; } = value;
}
