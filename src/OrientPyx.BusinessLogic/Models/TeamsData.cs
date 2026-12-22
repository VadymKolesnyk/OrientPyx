using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>A relay group's settings on the day (Р-27…Р-29, Р-35), edited on the groups page.</summary>
/// <param name="RestartTimes">Restart time of day per leg (legs 2…N); a missing leg has no restart.</param>
/// <param name="CourseMode">How each leg gets its course (Р-41).</param>
/// <param name="TeamCourseSet"><see cref="RelayCourseMode.TeamSet"/>: the group's default set («A B»).</param>
/// <param name="CourseCodes">The group's named courses on the day (read only — edited with the variants).</param>
public sealed record RelayGroupSettings(
    Guid SettingsId,
    Guid GroupId,
    string GroupName,
    int LegCount,
    TimeSpan? MassStartTime,
    IReadOnlyDictionary<int, TimeSpan> RestartTimes,
    RelayRestartRanking RestartRanking,
    RelayCourseMode CourseMode = RelayCourseMode.Group,
    string TeamCourseSet = "",
    IReadOnlyList<string>? CourseCodes = null)
{
    /// <summary>A relay group; false for a team format without legs (rogaine, <see cref="LegCount"/> = 0).</summary>
    public bool HasLegs => LegCount > 0;
}

/// <summary>Everything the «Команди» page shows for the current day: relay groups and teams, and the rogaine ones (no
/// legs).</summary>
public sealed record TeamsData(
    IReadOnlyList<RelayGroupSettings> Groups,
    IReadOnlyList<TeamRow> Teams,
    IReadOnlyList<RelayRunner> Runners);

/// <summary>One relay team with its legs and its computed result (null before anything is computed).
/// <see cref="Number"/> is null until the team is given one; <see cref="Unplaced"/> lists the team's runners without a
/// leg («без етапу» — more runners than legs in an import), each to be put on a leg or taken off the team.
/// <see cref="AssignedCourseSet"/>: the courses assigned to the team's leg numbers (OCAD), in leg order — its «набір на
/// команду» while <see cref="CourseSet"/> is blank. <see cref="NumberCourses"/>: those of them that name the team's
/// group — moving the team to another group is asked first, since they stop applying there.</summary>
public sealed record TeamRow(
    Guid Id,
    Guid GroupId,
    int? Number,
    string Name,
    Guid? ClubId,
    Guid? RegionId,
    bool OutOfCompetition,
    FinishStatus? StatusOverride,
    IReadOnlyList<RelayLegRow> Legs,
    TeamDayResult? Result,
    string CourseSet = "")
{
    public IReadOnlyList<RelayUnplacedRunner> Unplaced { get; init; } = [];

    /// <summary>False for a team without legs (rogaine): its runners are <see cref="Members"/>, it has no legs, no team
    /// result (each member has their own) and no «без етапу».</summary>
    public bool HasLegs { get; init; } = true;

    /// <summary>A team without legs (rogaine): its runners, in the day's order.</summary>
    public IReadOnlyList<RelayUnplacedRunner> Members { get; init; } = [];

    public string AssignedCourseSet { get; init; } = string.Empty;

    public IReadOnlyList<RelayNumberCourse> NumberCourses { get; init; } = [];

    /// <summary>The group's composition rules for the team's runners on legs (sum of ages, sex); null when the group asks
    /// none.</summary>
    public RelayComposition? Composition { get; init; }

    /// <summary>A rogaine team's composition (2–3 runners, sexes, ages); null for a relay team.</summary>
    public TeamComposition? TeamComposition { get; init; }
}

/// <summary>
/// A course a team's leg number was given in the team's group («101.2» → B, «Варіанти за номерами», Р-41). Moved to
/// another group, the team no longer runs it: the results take only the rows that name the team's group (or none).
/// </summary>
public sealed record RelayNumberCourse(int TeamNumber, int Leg, string Course)
{
    /// <summary>The leg number «101.2».</summary>
    public string Bib => TeamNumbers.Bib(TeamNumber, Leg);
}

/// <summary>A team's runner without a leg («без етапу»).</summary>
public sealed record RelayUnplacedRunner(Guid LinkId, Guid ParticipantId, string FullName, string Chip);

/// <summary>One leg of a team: the runner on it (none when <see cref="LinkId"/> is null) and the leg's result.</summary>
public sealed record RelayLegRow(
    int Leg,
    Guid? LinkId,
    Guid? ParticipantId,
    string FullName,
    string Chip,
    RelayLegResult? Result,
    string BibCourse = "");

/// <summary>A participant who can run a leg: anyone of the competition; <see cref="LinkId"/> is their link on the
/// current day (null when they don't run it yet — assigning adds them to the day).</summary>
public sealed record RelayRunner(
    Guid ParticipantId,
    Guid? LinkId,
    string FullName,
    string Number,
    int? BirthYear,
    string Club,
    Guid? TeamId,
    int? TeamNumber,
    int? Leg);

/// <summary>An edit of a team's own fields (the legs are assigned separately); a null <see cref="Number"/> leaves
/// the team without a number.</summary>
public sealed record TeamEdit(
    Guid Id,
    Guid GroupId,
    int? Number,
    string Name,
    Guid? ClubId,
    Guid? RegionId,
    bool OutOfCompetition,
    FinishStatus? StatusOverride,
    string CourseSet = "");

/// <summary>«Присвоєння номерів» on «Команди»: a team's new number; null takes the number away.</summary>
public sealed record TeamNumberChange(Guid TeamId, int? Number);

/// <summary>The course of one leg number («100.2» → B) for <see cref="RelayCourseMode.ByBib"/> (Р-41); a blank
/// course clears it. <paramref name="GroupId"/> is the group the course belongs to; null = the group of the team
/// holding the number (none yet → the row names no group).</summary>
public sealed record LegCourseEntry(int TeamNumber, int Leg, string CourseKey, Guid? GroupId = null);
