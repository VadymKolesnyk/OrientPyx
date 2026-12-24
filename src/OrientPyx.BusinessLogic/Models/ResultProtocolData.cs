using OrientPyx.BusinessLogic.Disciplines;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Raw protocol data for one day, gathered by the editor service from the computed results: every group
/// that runs on the day, each with its course metadata and its participant rows (already carrying the
/// computed <see cref="ResultProtocolRow.Result"/>). The layer-neutral <c>IResultProtocolBuilder</c> turns
/// this — plus the user's settings + localized labels — into a renderable <see cref="ResultProtocolDocument"/>.
/// </summary>
public sealed record ResultProtocolData(
    IReadOnlyList<ResultProtocolGroup> Groups,
    ProtocolOfficialsData Officials)
{
    /// <summary>Back-compat overload: no officials configured.</summary>
    public ResultProtocolData(IReadOnlyList<ResultProtocolGroup> Groups)
        : this(Groups, ProtocolOfficialsData.None) { }

    /// <summary>The day's extra result columns (plugin columns, additional fields) a template may pick (§10.2).</summary>
    public IReadOnlyList<ExtraResultColumn> ExtraColumns { get; init; } = [];

    /// <summary>
    /// The tables a results list prints: <see cref="Groups"/>, except on a day whose teams are ranked with other groups'
    /// («Заліки») — then such a group's table holds the added teams too, and the additional rankings follow the groups. A
    /// team is in every table it is ranked in, so nothing that counts runners reads this list.
    /// </summary>
    public IReadOnlyList<ResultProtocolGroup> Sections
    {
        get => _sections ?? Groups;
        init => _sections = value;
    }

    private readonly IReadOnlyList<ResultProtocolGroup>? _sections;
}

/// <summary>
/// The raw officials gathered from the competition metadata, shared by the results and both start protocols:
/// the chief judge, chief secretary (each a name + optional judge category) and the jury (free multi-line
/// text, one member per line). The builders turn this into the document's trailing signature block. The
/// course-setter is NOT here — it is per-group (see <see cref="ResultProtocolGroup.CourseSetter"/>).
/// </summary>
public sealed record ProtocolOfficialsData(
    string ChiefJudge,
    string ChiefJudgeCategory,
    string ChiefSecretary,
    string ChiefSecretaryCategory,
    string Jury)
{
    public static readonly ProtocolOfficialsData None =
        new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
}

/// <summary>One group's section of raw protocol data: its name, course metadata, and participant rows.</summary>
public sealed record ResultProtocolGroup(
    string Name,
    /// <summary>Display order within the day (mirrors the day grid order).</summary>
    int Order,
    /// <summary>Course length in km, or null when unknown.</summary>
    decimal? DistanceKm,
    /// <summary>Number of running control points on the course, or null when unknown.</summary>
    int? ControlCount,
    /// <summary>Time limit (контрольний час) in seconds, or null when none.</summary>
    int? TimeLimitSeconds,
    /// <summary>True for a team discipline (rogaine): the builder groups the rows by team and shows a team
    /// sub-row (team place / score) above its members, instead of a flat per-person ranking.</summary>
    bool IsTeam,
    IReadOnlyList<ResultProtocolRow> Rows,
    /// <summary>Effective course-setter (начальник дистанції) for this group: the group's per-day override,
    /// else the competition default. Blank when none. Printed in the group caption.</summary>
    string CourseSetter = "",
    /// <summary>Optional judge category for the effective course-setter. Blank when none.</summary>
    string CourseSetterCategory = "",
    /// <summary>The rank-award calculation summary for this group (Додаток 90), or null when the group awards
    /// no rank (level None, or the validity conditions fail). When present and the awarded-rank column is
    /// shown, the builder prints it as an explanatory line under the group's table.</summary>
    GroupRankCalculation? RankCalculation = null,
    /// <summary>Relay group (Р-23): the day's teams of the group with their runners by leg. When set, the builder
    /// prints one team row (place, №, name, time, status) with its leg rows (100.1, runner, leg time, cumulative)
    /// under it, instead of a per-person ranking. Null for a non-relay group.</summary>
    IReadOnlyList<RelayProtocolTeam>? RelayTeams = null)
{
    /// <summary>The plugin columns of the group's discipline (<see cref="ExtraResultColumn.PluginKeys"/>); null when
    /// unknown — every plugin column is then shown.</summary>
    public IReadOnlyCollection<string>? PluginColumnKeys { get; init; }

    /// <summary>The group's discipline on the day (its own, else the day's).</summary>
    public DisciplineId Discipline { get; init; } = DisciplineId.SetCourse;

    /// <summary>The group's «віднятий час на перегонах» on the day, numbered by its course where it has them once; the builder
    /// prints them in the section sub-caption. Empty when none.</summary>
    public IReadOnlyList<CourseLeg> NeutralLegs { get; init; } = [];

    /// <summary>The course's climb in metres, or null when unknown.</summary>
    public int? ClimbMeters { get; init; }

    /// <summary>The group's id — what the team standings match a section by (a name changes with a rename).</summary>
    public Guid GroupId { get; init; }

    /// <summary>Who competes in the group on the day (the discipline strategy's <see cref="CompetitorModel"/>): individual
    /// results, relay teams (<see cref="RelayTeams"/>) or rogaine teams (rows grouped by <see cref="ResultProtocolRow.Team"/>).</summary>
    public CompetitorModel Competitors { get; init; } = CompetitorModel.Individual;

    /// <summary>True when the group's format scores control points (<c>UsesControlPointPoints</c>: за вибором за часом,
    /// рогейн) — its runners have «Бали» (<see cref="ParticipantDayResult.Score"/>).</summary>
    public bool UsesScore { get; init; }

    /// <summary>True for a table that ranks teams of several groups («Заліки»); its rows name their own group
    /// (<see cref="ResultProtocolRow.OwnGroup"/>).</summary>
    public bool IsCombined { get; init; }

    /// <summary>True when the group has this extra column: an additional field always, a plugin column only in a
    /// group of that plugin's discipline (a set-course group shows no «K» / «T·K» of a weighted relay on the day),
    /// «Група» only in a table of several groups.</summary>
    public bool Shows(ExtraResultColumn column) =>
        ReferenceEquals(column, ExtraResultColumn.RankingGroup) ? IsCombined :
        column.Plugin is null || PluginColumnKeys is null || PluginColumnKeys.Contains(column.Key);
}

/// <summary>One relay team in a protocol group: its identity, its computed result and one entry per leg.</summary>
public sealed record RelayProtocolTeam(
    int? Number,
    string Name,
    string ClubName,
    string RegionName,
    TeamDayResult? Result,
    IReadOnlyList<RelayProtocolLeg> Legs)
{
    /// <summary>The team (<c>Team.Id</c>) — what MOP keys a team by.</summary>
    public Guid Id { get; init; }
}

/// <summary>One leg of a relay team in a protocol: the runner's row (with their leg result in
/// <see cref="ParticipantDayResult.Leg"/>), or null when nobody runs the leg.</summary>
public sealed record RelayProtocolLeg(int Leg, ResultProtocolRow? Runner);

/// <summary>
/// The rank-award calculation for one group, surfaced under its results table so the printed protocol shows
/// <i>how</i> the «виконаний розряд» values were derived (Додаток 90). Mirrors the on-sheet line
/// "Клас дистанції: КМС ; Ранг змагань: 790 балів ; КМСУ 120% 00:24:08 ; I 135% 00:27:09 …": the course class
/// (the highest rank attainable in the applicable qualification bracket for the group's level), the computed
/// course rank, and one entry per attainable rank with its qualifying percentage and the result cut-off it
/// implies (the leader's time × % for a time discipline, the leader's score × % for a point-scoring one).
/// Raw values; the builder formats them into the printed line using localized labels.
/// </summary>
public sealed record GroupRankCalculation(
    /// <summary>The course-class label — the highest rank attainable at this course rank for the group's level
    /// (e.g. "КМС"). Blank when nothing is attainable.</summary>
    string CourseClass,
    /// <summary>The computed course rank (sum of the up-to-12 highest member rank point values).</summary>
    int Rank,
    /// <summary>The attainable ranks, highest first — each with its qualifying percentage and the result it
    /// implies against the group leader's.</summary>
    IReadOnlyList<RankCalculationEntry> Entries);

/// <summary>
/// One attainable rank within a <see cref="GroupRankCalculation"/>: the rank name, the qualifying percentage
/// of the leader's result, and the norm it gives (<c>RankQualificationEvaluator.Norm</c>, rounded in the runner's
/// favour) — a <see cref="CutoffTimeSeconds"/> in whole seconds for a time discipline (result no slower than this)
/// or a <see cref="CutoffScore"/> for a point-scoring one (score no lower). Exactly one cut-off is set per the
/// group's discipline; the other is null.
/// </summary>
public sealed record RankCalculationEntry(
    string RankName,
    int Percent,
    int? CutoffTimeSeconds,
    int? CutoffScore);

/// <summary>
/// One participant's raw row in a protocol group: the identity fields plus the computed day result. The
/// builder formats these into the configured columns; ordering (placed finishers first by place, then the
/// rest) is the builder's job.
/// </summary>
public sealed record ResultProtocolRow(
    string Number,
    string FullName,
    DateTimeOffset? BirthDate,
    string ClubName,
    string RegionName,
    string DusshName,
    string Coach,
    string Rank,
    /// <summary>The runner's team of the day (its name, else its number); blank for a teamless runner.</summary>
    string Team,
    ParticipantDayResult Result)
{
    /// <summary>The participant's additional field values by key (for the «field.*» extra columns).</summary>
    public IReadOnlyDictionary<string, string> Fields { get; init; } = NoFields;

    /// <summary>The participant this row is — the online snapshot keys a runner without a number by it.</summary>
    public Guid ParticipantId { get; init; }

    /// <summary>The runner's own group, in a table that ranks several groups' teams; blank otherwise.</summary>
    public string OwnGroup { get; init; } = string.Empty;

    /// <summary>The cell of an extra column in this row.</summary>
    public string Extra(ExtraResultColumn column) =>
        ReferenceEquals(column, ExtraResultColumn.RankingGroup) ? OwnGroup : column.Format(Result, Fields);

    /// <summary>The runner's team of the day (relay or rogaine); null off a team. A rogaine team block gathers its rows.</summary>
    public Guid? TeamId { get; init; }

    private static readonly IReadOnlyDictionary<string, string> NoFields = new Dictionary<string, string>();
}
