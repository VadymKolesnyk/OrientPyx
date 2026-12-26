namespace OrientPyx.BusinessLogic.Models;

// A values-only tree in the shape of IOF Data Standard 3.0 (ResultList / StartList). The names follow the standard's
// elements; the writer (DataAccess) only serialises it, in the element order of IOF.xsd. Times are whole seconds.

/// <summary>The message header: who made the file and when (<c>creator</c> / <c>createTime</c>).</summary>
public sealed record IofDocumentHeader(string Creator, DateTimeOffset CreateTime)
{
    /// <summary>The file carries <see cref="IofExtension"/>s: their namespace is declared on the root.</summary>
    public bool HasExtensions { get; init; }
}

/// <summary><c>&lt;Event&gt;</c>: name, start date (and end date for several races), organiser, the races of a
/// multi-day file (empty for one day).</summary>
public sealed record IofEvent(string Name, DateOnly StartDate, DateOnly? EndDate, string Organiser, IReadOnlyList<IofRace> Races);

/// <summary><c>&lt;Race&gt;</c> of a multi-race event: its number (= the day number), name and date.</summary>
public sealed record IofRace(int Number, string Name, DateOnly Date);

/// <summary><c>ResultList/@status</c>: <c>Complete</c> once every day of the file is closed, else <c>Snapshot</c>.</summary>
public enum IofResultListStatus
{
    Complete,
    Snapshot
}

/// <summary>IOF <c>ResultStatus</c> tokens the export uses (the names are the tokens).</summary>
public enum IofResultStatus
{
    OK,
    Finished,
    MissingPunch,
    Disqualified,
    DidNotFinish,
    OverTime,
    NotCompeting,
    DidNotStart,
    Active,
    Inactive
}

/// <summary><c>Organisation/@type</c> values the export writes.</summary>
public enum IofOrganisationType
{
    Club,
    NationalRegion
}

/// <summary><c>SplitTime/@status</c> — exactly the three values of the schema.</summary>
public enum IofSplitStatus
{
    OK,
    Missing,
    Additional
}

/// <summary><c>&lt;Person&gt;</c>: family + given name (both required by the schema), birth date, the FSOU code as
/// <c>&lt;Id type="FSOU"&gt;</c>.</summary>
public sealed record IofPerson(string Family, string Given, DateOnly? BirthDate, string? FsouId, Enums.Sex? Sex = null)
{
    /// <summary>The person's <c>ua:</c> elements; empty = no <c>Extensions</c>.</summary>
    public IReadOnlyList<IofExtension> Extensions { get; init; } = [];
}

/// <summary>
/// <c>&lt;Organisation&gt;</c>: its type, a stable numeric <c>Id</c> (MeOS imports a runner's club only with one), the name and
/// the same name as <c>ShortName</c> (the only club field LiveResults reads).
/// </summary>
public sealed record IofOrganisation(string Name, IofOrganisationType Type, int? Id = null, string? ShortName = null);

/// <summary>A course (<c>SimpleCourse</c> / <c>SimpleRaceCourse</c>): race number (class course of a multi-day file
/// only), name, family, length and climb in metres, number of controls. Every part is optional.</summary>
public sealed record IofSimpleCourse(
    int? RaceNumber, string? Name, string? Family, int? LengthMetres, int? NumberOfControls, int? ClimbMetres = null);

/// <summary><c>&lt;SplitTime&gt;</c>: the control code, the seconds since the start (absent for a missing control) and
/// the status.</summary>
public sealed record IofSplit(string Code, int? TimeSeconds, IofSplitStatus Status);

/// <summary><c>&lt;Score type="…"&gt;</c>.</summary>
public sealed record IofScore(string Type, decimal Value);

/// <summary>What a team member's <c>Position</c> / <c>TimeBehind</c> rank among (their required <c>@type</c>): everyone on
/// the same leg, or everyone who ran the same course.</summary>
public enum IofLegRankType
{
    Leg,
    Course
}

/// <summary>A relay runner's place and gap (whole seconds) on their leg (<see cref="IofLegRankType.Leg"/>) or among the runners
/// of their course (<see cref="IofLegRankType.Course"/>).</summary>
public sealed record IofLegRank(IofLegRankType Type, int Position, int TimeBehindSeconds);

/// <summary><c>&lt;OverallResult&gt;</c>: a team's result (relay, rogaine) or the multi-day total.</summary>
public sealed record IofOverallResult(
    int? TimeSeconds, int? TimeBehindSeconds, int? Position, IofResultStatus Status, IReadOnlyList<IofScore> Scores);

/// <summary>
/// One race result (<c>PersonRaceResult</c> / <c>TeamMemberRaceResult</c>). <see cref="Leg"/> / <see cref="LegOrder"/>
/// only for a team member; <see cref="RaceNumber"/> only in a multi-day file.
/// </summary>
public sealed record IofRaceResult
{
    public int? RaceNumber { get; init; }
    public int? Leg { get; init; }
    public int? LegOrder { get; init; }
    public string? Bib { get; init; }
    public DateTimeOffset? Start { get; init; }
    public DateTimeOffset? Finish { get; init; }
    public int? TimeSeconds { get; init; }
    public int? TimeBehindSeconds { get; init; }
    public int? Position { get; init; }

    /// <summary>A relay runner's leg place / gap (and the course one when the legs run named courses) — a team member's
    /// <c>Position</c> / <c>TimeBehind</c> need a <c>@type</c>, so <see cref="Position"/> is for a person only.</summary>
    public IReadOnlyList<IofLegRank> LegRanks { get; init; } = [];

    public IofResultStatus Status { get; init; }
    public IReadOnlyList<IofScore> Scores { get; init; } = [];
    public IofOverallResult? Overall { get; init; }
    public IofSimpleCourse? Course { get; init; }
    public IReadOnlyList<IofSplit> Splits { get; init; } = [];
    public string? Chip { get; init; }

    /// <summary>The result's <c>ua:</c> elements; empty = no <c>Extensions</c>.</summary>
    public IReadOnlyList<IofExtension> Extensions { get; init; } = [];
}

/// <summary><c>&lt;ResultList&gt;</c>.</summary>
public sealed record IofResultList(
    IofDocumentHeader Header, IofEvent Event, IofResultListStatus Status, IReadOnlyList<IofClassResult> Classes);

/// <summary><c>&lt;ClassResult&gt;</c>: the class name, its course per race, the people and the teams.</summary>
public sealed record IofClassResult(
    string ClassName,
    IReadOnlyList<IofSimpleCourse> Courses,
    IReadOnlyList<IofPersonResult> Persons,
    IReadOnlyList<IofTeamResult> Teams);

/// <summary><c>&lt;PersonResult&gt;</c>: one person with a result per race of the file.</summary>
public sealed record IofPersonResult(IofPerson Person, IofOrganisation? Organisation, IReadOnlyList<IofRaceResult> Results);

/// <summary><c>&lt;TeamResult&gt;</c>: name (required, may be empty), organisation, team number, members.</summary>
public sealed record IofTeamResult(
    string Name, IofOrganisation? Organisation, string? Bib, IReadOnlyList<IofTeamMemberResult> Members);

/// <summary><c>&lt;TeamMemberResult&gt;</c>.</summary>
public sealed record IofTeamMemberResult(IofPerson Person, IofOrganisation? Organisation, IofRaceResult Result);

/// <summary>One race start (<c>PersonRaceStart</c> / <c>TeamMemberRaceStart</c>).</summary>
public sealed record IofRaceStart
{
    public int? RaceNumber { get; init; }
    public int? Leg { get; init; }
    public int? LegOrder { get; init; }
    public string? Bib { get; init; }
    public DateTimeOffset? Start { get; init; }
    public IofSimpleCourse? Course { get; init; }
    public string? Chip { get; init; }
}

/// <summary><c>&lt;StartList&gt;</c>.</summary>
public sealed record IofStartList(IofDocumentHeader Header, IofEvent Event, IReadOnlyList<IofClassStart> Classes);

/// <summary><c>&lt;ClassStart&gt;</c>.</summary>
public sealed record IofClassStart(
    string ClassName,
    IReadOnlyList<IofSimpleCourse> Courses,
    IReadOnlyList<IofPersonStart> Persons,
    IReadOnlyList<IofTeamStart> Teams);

/// <summary><c>&lt;PersonStart&gt;</c>: one person with a start per race of the file (the schema needs at least one).</summary>
public sealed record IofPersonStart(IofPerson Person, IofOrganisation? Organisation, IReadOnlyList<IofRaceStart> Starts);

/// <summary><c>&lt;TeamStart&gt;</c>.</summary>
public sealed record IofTeamStart(
    string? Name, IofOrganisation? Organisation, string? Bib, IReadOnlyList<IofTeamMemberStart> Members);

/// <summary><c>&lt;TeamMemberStart&gt;</c>.</summary>
public sealed record IofTeamMemberStart(IofPerson Person, IofOrganisation? Organisation, IofRaceStart Start);

/// <summary><c>&lt;EntryList&gt;</c>.</summary>
public sealed record IofEntryList(
    IofDocumentHeader Header, IofEvent Event, IReadOnlyList<IofTeamEntry> Teams, IReadOnlyList<IofPersonEntry> Persons);

/// <summary><c>&lt;PersonEntry&gt;</c>: one person in one class with one chip; <see cref="RaceNumbers"/> — the days it is for
/// (empty in a file of one day). A person entered differently on other days has an entry for each.</summary>
public sealed record IofPersonEntry(
    IofPerson Person, IofOrganisation? Organisation, string? Chip, string? ClassName, IReadOnlyList<int> RaceNumbers,
    IofAssignedFee? Fee, DateTimeOffset? EntryTime);

/// <summary><c>&lt;TeamEntry&gt;</c>: a relay team or a rogaine patrol of one day.</summary>
public sealed record IofTeamEntry(
    string Name, IofOrganisation? Organisation, IReadOnlyList<IofTeamEntryPerson> Members, string? ClassName, int? RaceNumber);

/// <summary><c>&lt;TeamEntryPerson&gt;</c>: a relay runner on their leg (null = none yet), a patrol member on leg 1 with a
/// <see cref="LegOrder"/>.</summary>
public sealed record IofTeamEntryPerson(
    IofPerson Person, IofOrganisation? Organisation, int? Leg, int? LegOrder, string? Chip, IofAssignedFee? Fee);

/// <summary><c>&lt;AssignedFee&gt;</c>: the fee's name (required), whether it is the raised one (<c>Fee/@type="Late"</c>) and
/// the amount paid.</summary>
public sealed record IofAssignedFee(string Name, bool Late, decimal? Paid);
