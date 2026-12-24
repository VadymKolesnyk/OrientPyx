using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The computed run result for one participant on one day, derived from their chip's finish read-out.
/// When the chip was read more than once on the day, the <b>latest</b> read-out (highest sequence) is
/// used. Surfaced read-only on the participant tables, except <see cref="Status"/>, which a judge may
/// override (persisted on <c>ParticipantDay.ResultStatusOverride</c>).
/// </summary>
/// <param name="ActualStart">The chip's own read-out start (<c>FinishReadout.StartTime</c>) only; null
/// when the chip recorded no start box. Distinct from the assigned start time.</param>
/// <param name="FinishTime">The latest read-out's finish time; null when none.</param>
/// <param name="Status">The effective status: the override when set, else the discipline's computed
/// finish status (<see cref="FinishStatus.None"/> when nothing applies).</param>
/// <param name="Override">The raw manual override (null when none) — lets the UI show the status
/// dropdown as "auto" vs an explicit pick, distinct from the effective <see cref="Status"/>.</param>
/// <param name="Computed">The discipline-computed status with NO override applied — what "auto" would
/// resolve to if the override were cleared. The status dropdown's "(… — автоматично)" sentinel reflects
/// THIS, not the effective <see cref="Status"/> (which already folds in the override).</param>
/// <param name="ResultTime">finish − resolved-start (chip start, else the assigned start paired with
/// the finish date) − the group's «віднятий час на перегонах» (<see cref="Neutral"/>), only when <see cref="Status"/> is
/// <see cref="FinishStatus.Ok"/>.</param>
/// <param name="Place">1-based rank within the group on the day, only for an <see cref="FinishStatus.Ok"/>
/// result (rogaine ranks by score then time, others by time); null otherwise. Ties share a place. Always
/// null for an <see cref="OutOfCompetition"/> runner in a personal discipline (they show «П/К», not a rank).</param>
/// <param name="Score">Total points collected for a point-scoring (rogaine) discipline; null otherwise.</param>
/// <param name="HasReadout">True when a read-out on the day matched this participant's chip.</param>
public sealed record ParticipantDayResult(
    DateTimeOffset? ActualStart,
    DateTimeOffset? FinishTime,
    FinishStatus Status,
    FinishStatus? Override,
    FinishStatus Computed,
    TimeSpan? ResultTime,
    int? Place,
    int? Score,
    bool HasReadout)
{
    /// <summary>An empty result for a participant whose chip was never read on the day.</summary>
    public static readonly ParticipantDayResult Empty =
        new(null, null, FinishStatus.None, null, FinishStatus.None, null, null, null, HasReadout: false);

    /// <summary>Anything but OK and the blank <see cref="FinishStatus.None"/>. Drives the red status text.</summary>
    public bool StatusIsProblem => Status is not (FinishStatus.Ok or FinishStatus.None);

    /// <summary>
    /// «Поза конкурсом» in a PERSONAL (non-team) discipline: scored normally, but not placed and not
    /// occupying a position — others rank as if they were absent, and the place column shows
    /// <see cref="OutOfCompetitionMark"/>. Team (rogaine) поза конкурсом goes through the team pass instead.
    /// </summary>
    public bool OutOfCompetition { get; init; }

    /// <summary>The language-neutral marker shown in the place column for an <see cref="OutOfCompetition"/>
    /// runner (Ukrainian «поза конкурсом» → «П/К»).</summary>
    public const string OutOfCompetitionMark = "П/К";

    /// <summary>
    /// The read-out recorded a start box, a finish box, or at least one punch. Deliberately broader than
    /// <see cref="ActualStart"/>: a mass/assigned start has no start box, so the start punch alone cannot
    /// answer «did they run». This is what the points formula's <c>N_с</c> counts.
    /// </summary>
    public bool WasOnCourse { get; init; }

    /// <summary>
    /// The controls that make up <see cref="Score"/> (rogaine only), each with its point value, in
    /// ascending control order — for a per-control breakdown tooltip on the «Бали» column. For a teamed
    /// runner these are the team's common controls (the ones that scored for the team), so it matches the
    /// team Бали shown; for a teamless (поза конкурсом) runner they are that runner's own scored controls.
    /// Empty for a non-scoring discipline or when nothing scored.
    /// </summary>
    public IReadOnlyList<ScoreLine> ScoreBreakdown { get; init; } = [];

    /// <summary>Gross points before the over-time penalty and the bonus (the "X" in "X − Y = Z"); null when no
    /// penalty applied (then <see cref="Score"/> alone is the total). Any point-scoring format; for a teamed rogaine
    /// runner the team's.</summary>
    public int? ScoreGross { get; init; }

    /// <summary>Points the over-time penalty actually took off <see cref="ScoreGross"/> (the "Y"); null when none.
    /// Any point-scoring format; for a teamed rogaine runner the team's.</summary>
    public int? ScorePenalty { get; init; }

    /// <summary>
    /// The judge's points correction («бонус») applied to this result, or null when none was entered. For a
    /// teamed rogaine runner this is the team correction actually folded into <see cref="Score"/> (the
    /// smallest entered member bonus), so the «Бали» tooltip's "+бонус" line matches the team total; for
    /// everyone else it is this participant's own entered bonus. Folded into <see cref="Score"/> already.
    /// </summary>
    public int? Bonus { get; init; }

    /// <summary>
    /// The ranking points («Очки») awarded for this result by the group's effective points rule (the group's
    /// per-day override, else the competition default), or null when no rule applies / the result is not
    /// rankable. Decimal with two fractional digits. The rule is either a placement table (keyed by
    /// <see cref="Place"/>) or a formula over the runner's time/score relative to the group leader — see
    /// <c>PointsRuleEvaluator</c>. A non-OK or out-of-competition runner earns no points (null).
    /// </summary>
    public decimal? Points { get; init; }

    /// <summary>
    /// The team's places in the rankings of the day besides its own group's (<see cref="Place"/>), in the protocol's order
    /// — «Ч45 – 3, Абсолют – 7» (a rogaine's «Заліки»); empty otherwise.
    /// </summary>
    public IReadOnlyList<TeamRankingPlace> ExtraPlaces { get; init; } = [];

    /// <summary>
    /// The awarded sports rank («виконаний розряд», Додаток 90) earned by this result, or null when none.
    /// Computed per group from the group's rank level and the course-rank-vs-result-percentage lookup in the
    /// editable qualification table (or «МСУ» for the top-N when the group sets a master count). Blank for a
    /// non-OK / out-of-competition runner, a group that awards no ranks, or a group failing the validity
    /// conditions (too few participants / regions). See <c>RankQualificationEvaluator</c>.
    /// </summary>
    public string? AwardedRank { get; init; }

    /// <summary>
    /// The result time the runner is ranked by: <see cref="ResultTime"/> after the discipline's time adjustment
    /// (Р-6), with full precision (only its text drops the fraction — <see cref="ShownTime"/>). Equal to
    /// <see cref="ResultTime"/> for the built-in disciplines. Points by formula use it (Р-9); ranks use the actual <see cref="ResultTime"/> (Р-7).
    /// </summary>
    public TimeSpan? AdjustedTime { get; init; }

    /// <summary>
    /// How many fractional digits <see cref="RankingTime"/> is shown with (<see cref="ShownTime"/>): 0 — whole
    /// seconds; 1–3 when another result of the group shows the same second (and score) but has another place, so the
    /// printed times tell the places apart. A relay runner keeps 0 (the team carries it).
    /// </summary>
    public int TimeDecimals { get; init; }

    /// <summary>
    /// The time shown as the result and measured for «Відставання» — the one the places are ranked by
    /// (<see cref="AdjustedTime"/>, falling back to <see cref="ResultTime"/>). Same as <see cref="ResultTime"/>
    /// for the built-in disciplines; for a plugin that corrects the time (penalty, T·K) the printed result
    /// then agrees with the place order.
    /// </summary>
    public TimeSpan? RankingTime => AdjustedTime ?? ResultTime;

    /// <summary>
    /// What the group's «віднятий час на перегонах» took off this run — already left out of <see cref="ResultTime"/> (and so of the
    /// adjusted time, places and points); <see cref="NeutralDeduction.None"/> when nothing.
    /// </summary>
    public NeutralDeduction Neutral { get; init; } = NeutralDeduction.None;

    /// <summary>Every required control the run missed (Р-52a); empty unless an ordered course gave MP.</summary>
    public IReadOnlyList<string> Missed { get; init; } = [];

    /// <summary>Discipline-specific values for this result (e.g. a plugin's penalty), keyed by the discipline's
    /// column key. Empty for the built-in disciplines.</summary>
    public IReadOnlyDictionary<string, object?> Extra { get; init; } = EmptyExtra;

    /// <summary>Why a discipline rule withheld this OK result from ranking (e.g. a missing coefficient, Р-48): no
    /// place and no points, the time still shows. Null when it is ranked normally.</summary>
    public string? UnrankedReason { get; init; }

    /// <summary>The <see cref="UnrankedReason"/> of a run whose finish is earlier than its start (a localization key).</summary>
    public const string FinishBeforeStartReason = "Result.Unranked.FinishBeforeStart";

    /// <summary>The finish is earlier than the start: no time, no place until the start, the finish or the chip is corrected.</summary>
    public bool FinishBeforeStart => UnrankedReason == FinishBeforeStartReason;

    /// <summary>Relay: the team this runner ran for (Р-21); null outside a relay. Its place/points are the
    /// runner's <see cref="Place"/>/<see cref="Points"/>.</summary>
    public TeamDayResult? Team { get; init; }

    /// <summary>Relay: this runner's leg (start, leg time, cumulative, restart / pending); null outside a relay.</summary>
    public RelayLegResult? Leg { get; init; }

    /// <summary>Relay: the MP detail of the leg as judged in its sequence against its own course (Р-41) — what the
    /// read-out log shows; empty otherwise.</summary>
    public string StatusDetail { get; init; } = string.Empty;

    /// <summary>How <see cref="StatusDetail"/> reads.</summary>
    public FinishDetailKind StatusDetailKind { get; init; } = FinishDetailKind.MissingControl;

    /// <summary>Relay: the leg number «100.2» shown instead of the participant number (Р-23); null outside a relay and
    /// while the team has no number (the participant number shows then).</summary>
    public string? LegBib => Team is { Number: not null } t && Leg is { } l ? t.Bib(l.Leg) : null;

    private static readonly IReadOnlyDictionary<string, object?> EmptyExtra = new Dictionary<string, object?>();
}

/// <summary>One control's contribution to the «Бали» total: the control code and its point value.</summary>
public sealed record ScoreLine(string Code, int Points);
