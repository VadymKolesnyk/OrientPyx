using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The raw data of an IOF 3.0 <c>CourseData</c> export of one day («Групи → Експорт дистанцій (IOF XML)»), read by the
/// editor from the day's snapshot: the competition, the day's control points and, per group of the day, its course (or
/// its named courses) and the numbers assigned to them. The layer-neutral <c>IIofExportBuilder.BuildCourseData</c> turns
/// it into an <see cref="IofCourseDataDocument"/>.
/// </summary>
/// <param name="EventName">The competition's name (with « — День N» for one day of several, added by the service).</param>
/// <param name="Organiser">The organiser, for the <c>Event</c>.</param>
/// <param name="Race">The day (its number, date and offset).</param>
/// <param name="DayCount">How many days the competition has (several ⇒ <c>raceNumber</c> = the day number).</param>
public sealed record IofCourseExportData(
    string EventName,
    string Organiser,
    IofRaceData Race,
    int DayCount,
    IReadOnlyList<ControlPoint> Controls,
    IReadOnlyList<IofCourseExportGroup> Groups)
{
    public static readonly IofCourseExportData Empty = new(
        string.Empty, string.Empty, new IofRaceData(Guid.Empty, 0, DateOnly.FromDateTime(DateTime.Today), TimeSpan.Zero, false),
        0, [], []);
}

/// <summary>
/// One group of the day: its name and course order («S1 31 32 F1» or a «mixed» pattern), its length, and — when it runs
/// named courses (scatter; a relay whose legs run named courses) — those courses and the numbers assigned to them.
/// </summary>
/// <param name="ClimbMeters">The climb of the group's own order; named courses are written without one.</param>
/// <param name="IsRelay">A relay group: its numbers are teams (<c>TeamCourseAssignment</c>).</param>
/// <param name="UsesVariants">The group runs its named courses (<see cref="Variants"/>), not its own order.</param>
/// <param name="CoursePerLeg">«Своя на кожен етап»: each named course belongs to its <c>Leg</c>.</param>
/// <param name="Numbers">The course of each number and leg («Варіанти за номерами»), by the course code.</param>
public sealed record IofCourseExportGroup(
    string Name,
    string CourseOrder,
    decimal? DistanceKm,
    bool IsRelay,
    bool UsesVariants,
    bool CoursePerLeg,
    IReadOnlyList<GroupCourseVariant> Variants,
    IReadOnlyList<IofCourseExportNumber> Numbers,
    int? ClimbMeters = null);

/// <summary>A number (a team, or a runner of a scatter group) and the course code of each of its legs.</summary>
public sealed record IofCourseExportNumber(int Number, string? TeamName, IReadOnlyList<IofCourseExportLeg> Legs);

/// <summary>Leg → course code.</summary>
public sealed record IofCourseExportLeg(int Leg, string Code);
