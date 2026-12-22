using CommunityToolkit.Mvvm.ComponentModel;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>The per-day fields the roster ("Мандатка") groups into collapsible blocks.</summary>
public enum RosterField
{
    Groups,
    // Relay, only on the days that run one (DayIds): the leg number «100.2» (read-only, Р-23) beside «Номер», and the
    // team's name («Команда», like a rogaine team), its number and the runner's leg after the identity columns.
    Relay,
    RelayTeam,
    RelayTeamNumber,
    RelayLeg,
    Chips,
    // Per-day «Оплата», only while the competition charges the entry fee per day (CompetitionInfo.PaymentPerDay);
    // otherwise the payment is one competition-level identity column and this block is not built at all.
    Payment,
    // Per-day raised (late) entry fee flag, only while the competition charges per day; otherwise the
    // raised fee is one competition-level column and this block is not built at all.
    RaisedFee,
    StartTimes,
    OutOfCompetition,

    // Computed run-result fields (read-only except ResultStatus). These blocks always render one column
    // per day (the collapse toggle is hidden for them — a merged read-only summary isn't meaningful).
    ActualStart,
    Finish,
    ResultStatus,
    Result,
    Place,
    // «Інші заліки» — the team's places besides its own group's, only when some day ranks teams together (DayIds).
    OtherRankings,
    // Editable points correction («бонус»), only on point-scoring days; sits before Score (cause→effect).
    Bonus,
    Score,
    // Ranking points («Очки»), computed from the group's points rule; shown on every day (read-only).
    Points,
    // Awarded sports rank («Виконаний розряд», Додаток 90), computed per group (read-only).
    AwardedRank
}

/// <summary>
/// One collapsible block of per-day columns in the roster ("Мандатка") grid — a single field
/// (group, chip, …) shown across every day. Collapsed (the default) it renders one merged cell per
/// row; expanded it renders one column per day. The block's "relevant days" rule decides which day
/// cells the merged view considers and writes to: <b>Groups</b> spans all days, while <b>Chips</b>
/// (and future per-member fields) span only the days the participant runs.
///
/// State is held in-memory by the page (a singleton VM) and is not persisted.
/// </summary>
public sealed partial class RosterFieldBlockViewModel : ObservableObject
{
    private readonly Func<RosterDayCellViewModel, bool> _isRelevant;

    public RosterFieldBlockViewModel(
        RosterField field,
        string labelKey,
        Func<RosterDayCellViewModel, bool> isRelevant)
    {
        Field = field;
        LabelKey = labelKey;
        _isRelevant = isRelevant;
    }

    /// <summary>Which per-day field this block shows.</summary>
    public RosterField Field { get; }

    /// <summary>Localization key for the block's name on its toggle button ("Групи" / "Чіпи").</summary>
    public string LabelKey { get; }

    /// <summary>True while the block shows a single merged cell instead of one column per day.</summary>
    [ObservableProperty]
    private bool _isCollapsed = true;

    /// <summary>True when this block's merged view should consider/write the given day cell.</summary>
    public bool IsRelevant(RosterDayCellViewModel cell) => _isRelevant(cell);

    /// <summary>
    /// The days this block has columns for; null = every day. The «Естафета» block spans only the relay days (an empty
    /// set drops it), set by the page on each load.
    /// </summary>
    public IReadOnlyCollection<Guid>? DayIds { get; set; }
}
