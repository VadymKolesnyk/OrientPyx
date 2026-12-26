using OrientPyx.BusinessLogic.Disciplines;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>Which IOF 3.0 list the export writes.</summary>
public enum IofListKind
{
    /// <summary><c>&lt;ResultList&gt;</c> — results with splits.</summary>
    ResultList,

    /// <summary><c>&lt;StartList&gt;</c> — the start list.</summary>
    StartList,

    /// <summary><c>&lt;EntryList&gt;</c> — the entries.</summary>
    EntryList
}

/// <summary>Which affiliation fills a runner's single IOF <c>&lt;Organisation&gt;</c>.</summary>
public enum IofOrganisationSource
{
    /// <summary>The club; the region when the runner has no club.</summary>
    Club,

    /// <summary>The region (область); the club when the runner has no region.</summary>
    Region
}

/// <summary>
/// The raw data of an IOF XML export, gathered by the editor service from the same computed results the protocols
/// and the online snapshot use: the competition, and per exported day its protocol data, its groups' strategy answers
/// and its runners' extras. The layer-neutral <c>IIofExportBuilder</c> turns it into an <see cref="IofResultList"/> or
/// <see cref="IofStartList"/>; it knows nothing of strategies, files or the database.
/// </summary>
/// <param name="Days">The exported days in day-number order; one for a single-day file.</param>
/// <param name="Summary">The multi-day summary data (results of every day), for the «по сумі днів» totals of a
/// multi-day ResultList; null otherwise.</param>
/// <param name="SummarySettings">The «Підсумковий протокол» settings the totals follow; null = the defaults (the page
/// fills the app-level default in when the competition has none, as the summary page does).</param>
public sealed record IofExportData(
    IofEventData Event,
    IReadOnlyList<IofDayExport> Days,
    SummaryProtocolData? Summary = null,
    SummaryProtocolSettings? SummarySettings = null)
{
    public static readonly IofExportData Empty = new(new IofEventData(string.Empty, string.Empty, 0), []);
}

/// <summary>The competition: its name, organiser and how many days it has.</summary>
public sealed record IofEventData(string CompetitionName, string Organiser, int DayCount);

/// <summary>One exported day (an IOF race): its number, the date the times are written on, the offset of that date
/// and whether the day is closed (<c>EventDay.IsLocked</c> — decides «not started yet» vs «did not start»).</summary>
public sealed record IofRaceData(Guid DayId, int DayNumber, DateOnly Date, TimeSpan Offset, bool IsLocked);

/// <summary>
/// One day of the export: the day's result protocol data (ResultList) or start protocol data (StartList), the
/// strategy answers of every group of the day by group name (case- and homoglyph-insensitive), and every runner's
/// extras by participant id.
/// </summary>
public sealed record IofDayExport(
    IofRaceData Race,
    ResultProtocolData? Results,
    StartProtocolData? Starts,
    IReadOnlyDictionary<string, IofClassInfo> Classes,
    IReadOnlyDictionary<Guid, IofRunnerData> Runners)
{
    /// <summary>The day's entries (EntryList only), in the day's order.</summary>
    public IReadOnlyList<IofEntryRow> Entries { get; init; } = [];
}

/// <summary>
/// One runner's entry on a day: the affiliation, the group, the chip, the payment (null — none, or not a number) and the
/// raised fee, when the entry was made, and the team with its own affiliation and the runner's leg.
/// <see cref="PaymentPerDay"/> false: the payment is the runner's for the whole competition, the same on every day.
/// </summary>
public sealed record IofEntryRow(
    Guid ParticipantId, string FullName, DateTimeOffset? BirthDate, string ClubName, string RegionName, string GroupName,
    string Chip, decimal? Paid, bool RaisedFee, bool PaymentPerDay, DateTimeOffset CreatedAt, IofEntryTeam? Team, int? Leg);

/// <summary>The team of an entry.</summary>
public sealed record IofEntryTeam(Guid Id, int? Number, string Name, string ClubName, string RegionName);

/// <summary>
/// What a group's discipline says, collected by the editor so the builder never asks a strategy: the course length,
/// climb and control count the protocol prints, the competitor model, whether it scores points and whether its relay legs
/// run named courses (then the class has no single course).
/// </summary>
public sealed record IofClassInfo(
    decimal? DistanceKm,
    int? ControlCount,
    CompetitorModel Competitors,
    bool UsesScore,
    bool HasLegCourses,
    int? ClimbMeters = null);

/// <summary>
/// A runner's extras on a day: the FSOU code, the chip, the assigned start, the start the discipline resolved for the
/// read-out (null without one — a relay leg uses its leg start instead), the splits (null without a read-out), the
/// named course they ran (scatter variant, relay leg course), if any, and their «Стать» (IOF <c>Person@sex</c>).
/// </summary>
public sealed record IofRunnerData(
    string FsouCode,
    string Chip,
    TimeSpan? AssignedStart,
    DateTimeOffset? ResolvedStart,
    SplitsView? Splits,
    IofRunnerCourse? Course,
    Enums.Sex? Sex = null,
    IofPersonDetails? Details = null);

/// <summary>What the program keeps about a participant and IOF has no element for (<see cref="IofExtensions"/>); blank =
/// none.</summary>
public sealed record IofPersonDetails(
    string SportsSchool, string Rank, string Coach, string Representative, string SportsSociety, bool FsouMember,
    int? ScoringTeamNumber, IReadOnlyList<IofFieldValue> Fields);

/// <summary>The non-blank value of an additional participant field.</summary>
public sealed record IofFieldValue(string Key, string Label, CustomFieldKind Kind, string Value);

/// <summary>A runner's named course: its code and, when the course file named it, the name and family it gave.</summary>
public sealed record IofRunnerCourse(string Code, string? SourceName, string? SourceFamily, int? ControlCount);

/// <summary>
/// The export's options: the groups to write (null = all), the affiliation source, birth dates, the event name and the
/// message header values (fixed in tests so the output is byte-stable). <see cref="DayLabel"/> names a race in a
/// multi-day file («День» → «День 2»). <see cref="RelayLegsAsPersons"/> writes every relay leg as a person of its own
/// class «&lt;група&gt; — <see cref="LegLabel"/> N» (RouteGadget reads only persons) instead of the teams.
/// </summary>
public sealed record IofExportOptions(
    IReadOnlySet<string>? Groups,
    IofOrganisationSource Organisation,
    bool IncludeBirthDates,
    string EventName,
    string Creator,
    DateTimeOffset CreateTime,
    string DayLabel = "День",
    bool RelayLegsAsPersons = false,
    string LegLabel = "етап")
{
    /// <summary>Writes what IOF has no element for into <c>Extensions</c> (<see cref="IofExtensions"/>); off, the file is
    /// plain IOF 3.0.</summary>
    public bool Extensions { get; init; }

    /// <summary>The additional data left out, by its choice id (<see cref="IofExtensions.PersonChoices"/>,
    /// <see cref="IofExtensions.FieldChoice"/>…); null = none.</summary>
    public IReadOnlySet<string>? HiddenFields { get; init; }

    /// <summary>The name of the entry fee (<c>AssignedFee/Fee/Name</c>, required by the schema).</summary>
    public string FeeLabel { get; init; } = "Стартовий внесок";

    /// <summary>A localization key → its text, for the plugin columns' labels; null = the labels are left out.</summary>
    public Func<string, string>? Text { get; init; }
}

/// <summary>
/// The saved options of the «Експорт IOF XML» page, per competition (<see cref="Entities.IofExportSettingsRow"/>).
/// The group choice is not kept — it depends on the day.
/// </summary>
public sealed class IofExportSettings
{
    public IofOrganisationSource Organisation { get; set; } = IofOrganisationSource.Club;

    /// <summary>Birth dates are written by default: the ranking needs them.</summary>
    public bool IncludeBirthDates { get; set; } = true;

    /// <summary>Several days in one file (Event/Race + <c>raceNumber</c>) instead of one day.</summary>
    public bool MultiDay { get; set; }

    /// <summary>The days ticked for a multi-day file; empty = every day.</summary>
    public List<Guid> DayIds { get; set; } = [];

    /// <summary>Results: every relay leg as a person of the class «&lt;група&gt; — етап N» (for RouteGadget), not the teams.</summary>
    public bool RelayLegsAsPersons { get; set; }

    /// <summary>The additional data (<see cref="IofExtensions"/>) in every IOF file — the page's, the auto-export's, the
    /// API's, the assistant's. On by default: it is published with results anyway.</summary>
    public bool Extensions { get; set; } = true;

    /// <summary>The additional data the user unticked, by its choice id (<see cref="IofExtensions.PersonChoices"/>…). What is
    /// left out is kept, not what is written, so a field added later is in the file.</summary>
    public List<string> HiddenFields { get; set; } = [];

    /// <summary>Entries: several days in one file, on by default (an entry is for the whole competition).</summary>
    public bool EntryMultiDay { get; set; } = true;
}
