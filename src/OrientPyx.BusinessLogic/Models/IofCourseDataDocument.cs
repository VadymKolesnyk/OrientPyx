namespace OrientPyx.BusinessLogic.Models;

// A values-only tree in the shape of IOF Data Standard 3.0 <CourseData> (Livelox, RouteGadget, MeOS and OCAD read it):
// one race — the day's controls, courses and who runs which course. The writer (DataAccess) only serialises it, in the
// element order of IOF.xsd. Lengths are whole metres.

/// <summary><c>&lt;CourseData&gt;</c>: the header, the event and the day's <see cref="IofRaceCourseData"/>.</summary>
/// <param name="Simplified">The courses whose «mixed» pattern IOF cannot say exactly (a nested block, «any 2 of 3»):
/// written as a plain run in random order. Not written; the caller may log them.</param>
public sealed record IofCourseDataDocument(
    IofDocumentHeader Header, IofEvent Event, IofRaceCourseData Race, IReadOnlyList<string> Simplified);

/// <summary><c>&lt;RaceCourseData&gt;</c> (its <c>raceNumber</c> = the day number in a competition of several days).</summary>
public sealed record IofRaceCourseData(
    int? RaceNumber,
    IofMapInfo? Map,
    IReadOnlyList<IofCourseDataControl> Controls,
    IReadOnlyList<IofCourseDataCourse> Courses,
    IReadOnlyList<IofClassCourseAssignment> ClassAssignments,
    IReadOnlyList<IofPersonCourseAssignment> PersonAssignments,
    IReadOnlyList<IofTeamCourseAssignment> TeamAssignments);

/// <summary><c>&lt;Map&gt;</c>: the scale and the corners of the controls' map positions (mm).</summary>
public sealed record IofMapInfo(int Scale, IofMapPoint TopLeft, IofMapPoint BottomRight);

/// <summary>A paper-map position in millimetres (<c>MapPosition</c>).</summary>
public sealed record IofMapPoint(double X, double Y);

/// <summary><c>Control/@type</c> / <c>CourseControl/@type</c> values the export writes.</summary>
public enum IofControlKind
{
    Control,
    Start,
    Finish
}

/// <summary><c>&lt;Control&gt;</c>: the code (<c>Id</c>), its kind, WGS-84 position and map position when known.</summary>
public sealed record IofCourseDataControl(
    string Code, IofControlKind Kind, double? Latitude, double? Longitude, IofMapPoint? MapPosition);

/// <summary><c>&lt;Course&gt;</c>: name, family (the variants of one group share it), length, climb and the controls in order.</summary>
public sealed record IofCourseDataCourse(
    string Name, string? Family, int? LengthMetres, IReadOnlyList<IofCourseControlStep> Controls,
    int? ClimbMetres = null);

/// <summary>
/// <c>&lt;CourseControl&gt;</c>: one step of a course — usually one control; several <see cref="Codes"/> = «punch one of
/// them»; <see cref="RandomOrder"/> = part of a run taken in any order. <see cref="LegLengthMetres"/> is the leg to it.
/// </summary>
public sealed record IofCourseControlStep(
    IofControlKind Kind, IReadOnlyList<string> Codes, int? LegLengthMetres, bool RandomOrder = false);

/// <summary><c>&lt;ClassCourseAssignment&gt;</c>: the class runs this course (or the courses of this family), on the given
/// legs when <see cref="Legs"/> is not empty.</summary>
public sealed record IofClassCourseAssignment(
    string ClassName, string? CourseName, string? CourseFamily, IReadOnlyList<int> Legs);

/// <summary><c>&lt;PersonCourseAssignment&gt;</c>: the runner with this number runs this course (a scatter map by number).</summary>
public sealed record IofPersonCourseAssignment(string Bib, string? ClassName, string CourseName, string? CourseFamily);

/// <summary><c>&lt;TeamCourseAssignment&gt;</c>: the course of each leg of the team with this number.</summary>
public sealed record IofTeamCourseAssignment(
    string Bib, string? TeamName, string? ClassName, IReadOnlyList<IofLegCourse> Legs);

/// <summary><c>&lt;TeamMemberCourseAssignment&gt;</c>: leg → course.</summary>
public sealed record IofLegCourse(int Leg, string CourseName, string? CourseFamily);
