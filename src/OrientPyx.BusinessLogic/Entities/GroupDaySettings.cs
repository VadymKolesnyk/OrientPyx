using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// A group's distance parameters for one specific day. The mere existence of this row means
/// "this group runs on this day"; deleting it removes the group from the day only.
/// </summary>
public class GroupDaySettings
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Owning <see cref="EventDay"/> id (foreign key by convention; no navigation).</summary>
    public Guid EventDayId { get; set; }

    /// <summary>Owning <see cref="Group"/> id (foreign key by convention; no navigation).</summary>
    public Guid GroupId { get; set; }

    /// <summary>Stable display/sort order within the day's grid.</summary>
    public int Order { get; set; }

    /// <summary>Control-point order as a free string, e.g. "S1 31 32 33 F". Parsed later.</summary>
    public string CourseOrder { get; set; } = string.Empty;

    /// <summary>Course length in kilometres; optional. Fractional (e.g. 4.5).</summary>
    public decimal? DistanceKm { get; set; }

    /// <summary>«Набір висоти» of the course in metres; null = unknown (nothing is printed). Information only — it
    /// never takes part in a result.</summary>
    public int? ClimbMeters { get; set; }

    /// <summary>
    /// Overrides the day's <see cref="EventDay.DefaultDiscipline"/> for this group when set;
    /// null means the group inherits the day default. Persisted as a string in the database.
    /// </summary>
    public DisciplineId? DisciplineOverride { get; set; }

    /// <summary>Time limit (контрольний час) in seconds; optional. Applies to every discipline.</summary>
    public int? TimeLimitSeconds { get; set; }

    /// <summary>
    /// «Макс. запізнення» in seconds: how long after the time limit a finish still counts (losing points per late
    /// minute); a later finish is OVT. Null = the discipline's default
    /// (<see cref="IDisciplineStrategy.DefaultMaxLate"/>, 30 min for rogaine and score-by-time). Only the formats
    /// that use <see cref="GroupColumn.MaxLate"/> read it.
    /// </summary>
    public int? MaxLateSeconds { get; set; }

    /// <summary>
    /// «Інтервал відмітки» in seconds: how far apart in time the members of a team may punch a control for it to score.
    /// Null = the discipline's default (<see cref="IDisciplineStrategy.DefaultPunchInterval"/>, 1 min for rogaine),
    /// 0 = not checked. Only the formats that use <see cref="GroupColumn.PunchInterval"/> read it.
    /// </summary>
    public int? PunchIntervalSeconds { get; set; }

    /// <summary>
    /// Overrides the competition-wide course-setter (<see cref="CompetitionInfo.CourseSetter"/>) for this
    /// group on this day; blank means the group inherits the competition default. Printed in the group's
    /// protocol caption.
    /// </summary>
    public string CourseSetter { get; set; } = string.Empty;

    /// <summary>Optional judge category for the per-group course-setter override. Blank = none.</summary>
    public string CourseSetterCategory { get; set; } = string.Empty;

    /// <summary>
    /// Minimum number of control points required to avoid disqualification; optional. Used by the
    /// score-by-count discipline.
    /// </summary>
    public int? RequiredControlCount { get; set; }

    /// <summary>
    /// Points deducted per minute of finishing late; optional. Used by the score-by-time discipline.
    /// </summary>
    public decimal? PenaltyPerMinute { get; set; }

    /// <summary>
    /// Overrides the competition-wide default points rule (<see cref="CompetitionInfo.DefaultPointsRuleId"/>)
    /// for this group on this day; null means the group inherits the competition default. The id references
    /// an application-level <c>PointsRule</c> (app.db). Scoring with this rule is a later feature.
    /// </summary>
    public Guid? PointsRuleId { get; set; }

    /// <summary>
    /// Which sports-rank level this group awards on this day (Додаток 90). <see cref="GroupRankLevel.None"/>
    /// means no ranks are computed for the group. Persisted as a string in the database.
    /// </summary>
    public GroupRankLevel RankLevel { get; set; } = GroupRankLevel.None;

    /// <summary>
    /// How many «Майстер спорту» titles to award in this group on this day: the top N placed runners get «МСУ» — in a
    /// relay, every runner of the top N teams — when the placed runners represent enough regions (Додаток 90, умови
    /// п. 2; <c>RankConditions</c>). Null/0 = none. Only meaningful when <see cref="RankLevel"/> is
    /// <see cref="GroupRankLevel.Adult"/> (juniors cannot earn МС).
    /// </summary>
    public int? MasterCount { get; set; }

    /// <summary>Relay: the number of legs (етапів) per team; null = not a relay / not set (treated as 1).</summary>
    public int? LegCount { get; set; }

    /// <summary>Relay: the mass start of leg 1 (time of day) when a runner has neither a start punch nor an
    /// assigned start (Р-27).</summary>
    public TimeSpan? MassStartTime { get; set; }

    /// <summary>Relay: restart times by leg (JSON object «leg → hh:mm:ss», legs 2…N), Р-29. Blank = none.
    /// Read and written through <c>RelayRestartTimes</c>.</summary>
    public string RestartTimesJson { get; set; } = string.Empty;

    /// <summary>Relay: how a team that used a restart is ranked (Р-35).</summary>
    public RelayRestartRanking RestartRanking { get; set; } = RelayRestartRanking.AfterClean;

    /// <summary>Relay: how each leg gets its course (Р-41). The named courses are the group's
    /// <see cref="GroupCourseVariant"/> rows.</summary>
    public RelayCourseMode CourseAssignmentMode { get; set; } = RelayCourseMode.Group;

    /// <summary>Relay <see cref="RelayCourseMode.TeamSet"/>: the group's default course set, codes separated by
    /// spaces («A B B»); a team's own <see cref="Team.CourseSet"/> and the courses assigned to its leg numbers
    /// (<see cref="LegCourseAssignment"/>, e.g. from OCAD) override it.</summary>
    public string TeamCourseSet { get; set; } = string.Empty;

    /// <summary>
    /// «Віднятий час на перегонах»: the legs whose time is taken out of the result, by control code — «45&gt;52», «&gt;31» (from the
    /// start), «61&gt;» (to the finish), separated by spaces; blank = none. The controls stay required; only the time
    /// between their punches is not counted. «45&gt;52@60» takes out at most 60 seconds, the rest counts. Read and written through <c>NeutralLegList</c>; written only by
    /// <c>IEventStore.SetNeutralLegsAsync</c> (the «Групи» row save leaves it alone).
    /// </summary>
    public string NeutralLegs { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}
