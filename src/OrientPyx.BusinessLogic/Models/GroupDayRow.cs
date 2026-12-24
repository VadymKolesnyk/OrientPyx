using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Flat read/write model for one group on one day: joins a <c>Group</c> (Name) with its
/// <c>GroupDaySettings</c> (course order, distance, discipline override, type-specific fields) so the
/// UI handles a single type per grid row. <see cref="DisciplineOverride"/> null means "inherit the
/// day default"; the effective discipline is <c>DisciplineOverride ?? DayDefaultDiscipline</c>.
/// </summary>
public sealed record GroupDayRow(
    Guid SettingsId,
    Guid GroupId,
    int Order,
    string Name,
    string CourseOrder,
    decimal? DistanceKm,
    DisciplineId? DisciplineOverride,
    DisciplineId DayDefaultDiscipline,
    int? TimeLimitSeconds,
    int? RequiredControlCount,
    decimal? PenaltyPerMinute,
    /// <summary>Per-group course-setter (начальник дистанції) override; blank = inherit the competition
    /// default. Printed in the group's protocol caption.</summary>
    string CourseSetter = "",
    /// <summary>Optional judge category for the per-group course-setter override; blank = none.</summary>
    string CourseSetterCategory = "",
    /// <summary>Per-group points-rule override (app-level PointsRule id); null = inherit the competition
    /// default (<c>CompetitionInfo.DefaultPointsRuleId</c>).</summary>
    Guid? PointsRuleId = null,
    /// <summary>Which sports-rank level this group awards on the day (Додаток 90). None = no ranks.</summary>
    GroupRankLevel RankLevel = GroupRankLevel.None,
    /// <summary>How many «Майстер спорту» titles to award to the top placed runners (adult groups);
    /// null = none.</summary>
    int? MasterCount = null,
    /// <summary>Earliest allowed birth year, inclusive ("не старше" — born this year or later); null = no
    /// lower bound. Group-level, editable from any day.</summary>
    int? MinBirthYear = null,
    /// <summary>Latest allowed birth year, inclusive ("не молодше" — born this year or earlier); null = no
    /// upper bound. Group-level, editable from any day.</summary>
    int? MaxBirthYear = null,
    /// <summary>How many participants are in this group on this day (read-only, auto-counted).</summary>
    int ParticipantCount = 0,
    /// <summary>How many named courses (scatter variants, relay leg courses) this group has on this day. Drives
    /// the bottom variants editor's header.</summary>
    int ScatterVariantCount = 0,
    /// <summary>Control-point count of the <b>longest</b> named course on this day — the grid's control-count cell
    /// reports this for a group with several courses (scatter, relay with leg courses) instead of counting the
    /// unused single-order field. 0 for a group with no named courses.</summary>
    int ScatterMaxControlCount = 0,
    /// <summary>Relay legs of the group on this day (unset = 1). Read here for the grid's «Етапів» column; it is
    /// written with the relay settings (<c>SaveRelayGroupSettingsAsync</c>), not by <c>UpdateGroupDayRowAsync</c>.</summary>
    int LegCount = 1,
    /// <summary>Relay: how the legs get their courses (read-only here, like <see cref="LegCount"/>).</summary>
    RelayCourseMode CourseMode = RelayCourseMode.Group,
    /// <summary>«Макс. запізнення» in seconds (rogaine, score-by-time): how long after the time limit a finish still
    /// counts, later = OVT; null = the discipline's default (30 min).</summary>
    int? MaxLateSeconds = null,
    /// <summary>«Мін. сума віку» of a veterans' relay (group-level, like the age window); null = none.</summary>
    int? MinAgeSum = null,
    /// <summary>«Віднятий час на перегонах» as stored (<c>NeutralLegList</c>); read-only here — written from the read-out page
    /// (<c>SetNeutralLegsAsync</c>), never by <c>UpdateGroupDayRowAsync</c>.</summary>
    string NeutralLegs = "",
    /// <summary>«Інтервал відмітки» in seconds (rogaine): how far apart the members of a team may punch a control;
    /// null = the discipline's default (1 min), 0 = not checked.</summary>
    int? PunchIntervalSeconds = null,
    /// <summary>«Набір, м» — the course's climb in metres; null = unknown.</summary>
    int? ClimbMeters = null);
