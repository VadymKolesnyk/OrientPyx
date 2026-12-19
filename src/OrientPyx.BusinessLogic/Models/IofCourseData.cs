using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Layer-neutral result of parsing an IOF interchange XML file (an OCAD/Condes course export).
/// Produced by <see cref="Interfaces.IIofXmlParser"/> and consumed by importers. Holds the
/// controls and courses found in the file, independent of any database entity or UI type so the
/// same parse output can feed both the control-point import and (later) the course/group import.
/// </summary>
public sealed class IofCourseData
{
    /// <summary>The detected IOF data-standard version, e.g. "2.0.3" or "3.0".</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Map scale (e.g. 4000 for 1:4000) when the file states one; otherwise null.</summary>
    public int? MapScale { get; init; }

    /// <summary>All control points (incl. start/finish) found in the file, in file order.</summary>
    public IReadOnlyList<IofControl> Controls { get; init; } = [];

    /// <summary>All courses found in the file, in file order. Empty for control-only files.</summary>
    public IReadOnlyList<IofCourse> Courses { get; init; } = [];

    /// <summary>IOF 3.0: the <c>raceNumber</c> of every <c>&lt;RaceCourseData&gt;</c> when the file holds more than one
    /// (one per race of a multi-race event); empty for a single-race file and for 2.0.3.</summary>
    public IReadOnlyList<int> RaceNumbers { get; init; } = [];

    /// <summary>The race whose courses were read (its <c>raceNumber</c>); null for a single-race file.</summary>
    public int? RaceNumber { get; init; }

    /// <summary>The file holds several races but none was asked for that it has — the courses are the first race's,
    /// and the import should ask which race to use.</summary>
    public bool RaceUnresolved { get; init; }

    /// <summary>
    /// The courses as the file assigns them to classes (<see cref="IofCourse.Classes"/>): one course per class, named by
    /// the class (a course the file gives several classes is copied to each); a course without classes stays as it is.
    /// Variations with legs (<c>AllowedOnLeg</c>) default to «своя на кожен етап». What the import does without
    /// «Розділення груп» (the assistant's course import).
    /// </summary>
    public IofCourseData ByFileClasses()
    {
        var courses = new List<IofCourse>();
        foreach (var course in Courses)
        {
            var use = course.HasLegs ? CourseVariationUse.RelayPerLeg : course.VariationUse;
            if (course.Classes.Count == 0)
                courses.Add(course.For(course.Name, use));
            else
                courses.AddRange(course.Classes.Select(c => course.For(c, use)));
        }
        return WithCourses(courses);
    }

    /// <summary>The same file with other courses (controls, scale and race kept).</summary>
    public IofCourseData WithCourses(IReadOnlyList<IofCourse> courses) => new()
    {
        Version = Version,
        MapScale = MapScale,
        Controls = Controls,
        Courses = courses,
        RaceNumbers = RaceNumbers,
        RaceNumber = RaceNumber,
        RaceUnresolved = RaceUnresolved
    };
}

/// <summary>A single control point parsed from an IOF file.</summary>
public sealed class IofControl
{
    /// <summary>Control code as written in the file, e.g. "31", "S1", "F". Trimmed.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>Kind of point inferred from the file (start/finish/regular).</summary>
    public ControlPointType Type { get; init; } = ControlPointType.Regular;

    /// <summary>WGS-84 latitude, when the file carried geographic coordinates; otherwise null.</summary>
    public double? Latitude { get; init; }

    /// <summary>WGS-84 longitude, when the file carried geographic coordinates; otherwise null.</summary>
    public double? Longitude { get; init; }

    /// <summary>
    /// Paper map X position in millimetres (<c>&lt;MapPosition&gt;</c>), when present; otherwise null.
    /// Combined with <see cref="IofCourseData.MapScale"/> this gives true ground distance on the map
    /// plane — the distance orienteering software prints — and is preferred over geographic
    /// coordinates, which the Web Mercator export distorts by 1/cos(latitude).
    /// </summary>
    public double? MapX { get; init; }

    /// <summary>Paper map Y position in millimetres (<c>&lt;MapPosition&gt;</c>), when present; otherwise null.</summary>
    public double? MapY { get; init; }

    /// <summary>IOF 3.0: the control's score in a score / rogaine course (<c>CourseControl/Score</c>, the first positive one
    /// the file gives the code) — «Бали» of the control point; null when the file gives none.</summary>
    public int? Score { get; init; }
}

/// <summary>A course (ordered sequence of control codes) parsed from an IOF file. «Розділення груп» rebuilds one per
/// group it splits the course into, carrying every property over.</summary>
public sealed class IofCourse
{
    /// <summary>Course name, e.g. "ЧА", "OPEN". Trimmed.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Total course length in metres when stated; otherwise null.</summary>
    public int? Length { get; init; }

    /// <summary>Total climb in metres when stated; otherwise null.</summary>
    public int? Climb { get; init; }

    /// <summary>Control codes in running order (start and finish included when present).</summary>
    public IReadOnlyList<string> ControlCodes { get; init; } = [];

    /// <summary>
    /// Distinct scatter («розсіювання») variants of this course, when the file defined more than one valid
    /// running order for the same course/family (2.0.3 multiple &lt;CourseVariation&gt;, 3.0 &lt;Course&gt;s
    /// sharing a &lt;CourseFamily&gt;). Empty for an ordinary single-order course. When populated the course's
    /// own <see cref="ControlCodes"/>/<see cref="Length"/>/<see cref="Climb"/> mirror the <b>first</b> variant
    /// (representative for display/distance); the importer detects a scatter course by <c>Variants.Count &gt; 1</c>.
    /// </summary>
    public IReadOnlyList<IofCourseVariant> Variants { get; init; } = [];

    /// <summary>
    /// Every variation the file defines for this course, in file order, each under its own code — identical running
    /// orders are <b>not</b> merged (an OCAD relay names «1AAAAA» and «4AAAAA» apart even when they run the same
    /// controls, and its team combinations refer to both). Empty when the file has fewer than two variations. A relay
    /// import stores these; a scatter import stores <see cref="Variants"/> unless the file assigns them to numbers.
    /// </summary>
    public IReadOnlyList<IofCourseVariant> AllVariants { get; init; } = [];

    /// <summary>
    /// The variation of each number and leg, as the course-setting program handed them out (2.0.3
    /// &lt;TeamCombination&gt;, 3.0 &lt;TeamCourseAssignment&gt; / &lt;PersonCourseAssignment&gt;). The codes are
    /// <see cref="AllVariants"/> codes. Empty when the file assigns nothing.
    /// </summary>
    public IReadOnlyList<IofTeamCombination> TeamCombinations { get; init; } = [];

    /// <summary>How the import treats the variations — chosen per course in «Розділення груп»; scatter by default.</summary>
    public CourseVariationUse VariationUse { get; init; } = CourseVariationUse.Scatter;

    /// <summary>
    /// The classes the file runs on this course (3.0 <c>&lt;ClassCourseAssignment&gt;</c> — the classes running the same
    /// courses on the same legs share one course; 2.0.3 <c>Course/ClassShortName</c>), in file order. «Розділення груп»
    /// offers them as the course's groups («Long A → Ч21, Ч35»); empty = the file says nothing (the name is split).
    /// </summary>
    public IReadOnlyList<string> Classes { get; init; } = [];

    /// <summary>True when the file allows the variations on given legs (<c>AllowedOnLeg</c>, <see cref="IofCourseVariant.Leg"/>)
    /// — a relay «своя на кожен етап».</summary>
    public bool HasLegs => AllVariants.Any(v => v.Leg is not null);

    /// <summary>A copy of this course for the group <paramref name="name"/> imported with <paramref name="use"/> — every
    /// property carried over but the file's classes.</summary>
    public IofCourse For(string name, CourseVariationUse use) => new()
    {
        Name = name,
        Length = Length,
        Climb = Climb,
        ControlCodes = ControlCodes,
        Variants = Variants,
        AllVariants = AllVariants,
        TeamCombinations = TeamCombinations,
        VariationUse = use,
        Pattern = Pattern
    };

    /// <summary>
    /// IOF 3.0: the course as a «mixed» pattern when the file gives it a choice — a <c>&lt;CourseControl&gt;</c> with
    /// several <c>&lt;Control&gt;</c> («punch one of them» → <c>[1: 31 32]</c>) or a run of controls marked
    /// <c>randomOrder="true"</c> («all, in any order» → <c>[3: 41 42 43]</c>). Null for a plain ordered course; then
    /// <see cref="ControlCodes"/> is the whole truth (with a pattern it lists the first alternative of each choice, for
    /// the distance). Ignored for a course with variations.
    /// </summary>
    public string? Pattern { get; init; }

    /// <summary>True when the file gives this course several variations — the import then asks how to use them.</summary>
    public bool HasVariations => AllVariants.Count > 1;

    /// <summary>The most legs a team combination of this course has (0 when there are none).</summary>
    public int CombinationLegCount => TeamCombinations.Count == 0 ? 0 : TeamCombinations.Max(t => t.Legs.Count == 0 ? 0 : t.Legs.Max(l => l.Leg));
}

/// <summary>One valid running order of a scatter course parsed from an IOF file: a display <see cref="Code"/>
/// (from the file's variant name, or A/B/… assigned by order) and the ordered control codes (start/finish
/// included when present, exactly like <see cref="IofCourse.ControlCodes"/>).</summary>
public sealed record IofCourseVariant(string Code, IReadOnlyList<string> ControlCodes, int? Length, int? Climb)
{
    /// <summary>The variation's name as the file wrote it (3.0 <c>Course/Name</c>, 2.0.3 variation <c>Name</c>); null
    /// when the file gave none. Stored on the variant so the IOF export names the course as the file did.</summary>
    public string? SourceName { get; init; }

    /// <summary>The family the file put the variation in (3.0 <c>CourseFamily</c>, 2.0.3 course name); null when none.</summary>
    public string? SourceFamily { get; init; }

    /// <summary>The relay leg the file allows the variation on (3.0 <c>ClassCourseAssignment/AllowedOnLeg</c>); null = any.
    /// A course allowed on several legs is one variation per leg.</summary>
    public int? Leg { get; init; }
}

/// <summary>The variations of one number («StartNo» of a team, or a runner's bib): leg → variation code.</summary>
public sealed record IofTeamCombination(int Number, IReadOnlyList<IofLegVariant> Legs);

/// <summary>The variation <see cref="Code"/> of one leg of a <see cref="IofTeamCombination"/>.</summary>
public sealed record IofLegVariant(int Leg, string Code);

/// <summary>How the import uses a course's variations («Розділення груп», per course).</summary>
public enum CourseVariationUse
{
    /// <summary>«Розсіювання»: the variants are running orders, each runner's detected from the read-out.</summary>
    Scatter,

    /// <summary>«Естафета», варіант за номером етапу: leg number «101.2» runs the variation assigned to it.</summary>
    RelayByBib,

    /// <summary>«Естафета», набір на команду: the team's variations are shared out over its legs in any order.</summary>
    RelayTeamSet,

    /// <summary>«Естафета», своя на кожен етап: leg N of every team runs a variation of leg N (<see cref="IofCourseVariant.Leg"/>).</summary>
    RelayPerLeg
}
