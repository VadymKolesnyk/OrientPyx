using System.Text.Json.Serialization;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Layer-neutral result of parsing a UOF participant file (the Ukrainian registration export,
/// <c>&lt;UOFData&gt;</c> root). Carries the competition-level organiser plus one
/// <see cref="UofParticipant"/> per <c>&lt;Sportsman&gt;</c>. Pure data — no files opened, no
/// entities produced — so it can feed the participant import without coupling the parser to storage.
/// </summary>
public sealed record UofParticipantData
{
    /// <summary>The organising body, from the file's top-level <c>&lt;Orgs&gt;</c> tag. May be blank.</summary>
    public string Organisation { get; init; } = string.Empty;

    public IReadOnlyList<UofParticipant> Participants { get; init; } = [];

    /// <summary>The additional fields the import fills from the records' <see cref="UofParticipant.Raw"/> values
    /// (an XML file's elements named like the field — chosen in the import window). Resolved into
    /// <see cref="UofParticipant.Fields"/> by the import itself; never sent over the network.</summary>
    [JsonIgnore]
    public IReadOnlyCollection<string> FileFieldKeys { get; init; } = [];

    /// <summary>The additional fields an OrientPyx IOF file describes (<c>ua:Field</c>, <see cref="IofExtensions"/>): one the
    /// competition lacks can be created by the import. Never sent over the network.</summary>
    [JsonIgnore]
    public IReadOnlyList<CustomField> FileFields { get; init; } = [];

    /// <summary>The file's root element — «UOFData», «EntryList», «StartList», «ResultList»; blank for CSV/Excel. The
    /// import window says what a ResultList brings (the runners, never their results). Never sent over the network.</summary>
    [JsonIgnore]
    public string SourceKind { get; init; } = string.Empty;

    /// <summary>IOF 3.0: the file's <c>&lt;Event&gt;</c> header (name, dates, races) — offered to fill the competition's blank
    /// name, dates and day dates; null for UOF / CSV and for a file without one. Never sent over the network.</summary>
    [JsonIgnore]
    public IofEventInfo? Event { get; init; }
}

/// <summary>The <c>&lt;Event&gt;</c> header of an IOF 3.0 file: its name, start / end date and races (number, name, date).</summary>
public sealed record IofEventInfo(
    string Name, DateOnly? StartDate, DateOnly? EndDate, IReadOnlyList<IofRaceInfo> Races);

/// <summary>One <c>&lt;Race&gt;</c> of an IOF event header: the race number (= the day number), its name and date.</summary>
public sealed record IofRaceInfo(int Number, string Name, DateOnly? Date);

/// <summary>
/// One athlete from a UOF file. Region/Club/Dussh/Group are the raw names as written in the file
/// (resolved to entities, created on demand, by the import). <see cref="DayNumbers"/> is the set of
/// 1-based day numbers the athlete competes on (parsed from <c>&lt;ProgEvent&gt;</c>, e.g. "1,2").
/// <see cref="Chip"/> is blank when the file had no chip or a literal "0".
/// </summary>
public sealed record UofParticipant
{
    public string FullName { get; init; } = string.Empty;

    /// <summary>Bib / start number; blank when none. UOF files carry none, but CSV/Excel may.</summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>Team name (team disciplines); blank when none. UOF files carry none, but CSV/Excel may.</summary>
    public string Team { get; init; } = string.Empty;

    public string Representative { get; init; } = string.Empty;
    public string FsouCode { get; init; } = string.Empty;
    public bool IsFsouMember { get; init; }
    public DateTimeOffset? BirthDate { get; init; }
    public string Rank { get; init; } = string.Empty;
    public string Payment { get; init; } = string.Empty;

    /// <summary>«Стать» as the file gives it (UOF <c>&lt;Pol&gt;</c> 1 / 0, IOF <c>Person@sex</c> M / F); null = none — the
    /// import then fills a blank one from the group. A CSV column mapped onto «Стать» arrives in <see cref="Fields"/>.</summary>
    public Enums.Sex? Sex { get; init; }

    /// <summary>«№ команди» in a team standing (UOF <c>&lt;RelayLeg&gt;</c> of a region team, «м.Київ8» → 8); null = none.
    /// Never a relay team number on a day (<see cref="RelayTeamNumber"/>).</summary>
    public int? ScoringTeamNumber { get; init; }

    /// <summary>«ФСТ» (UOF <c>&lt;FST&gt;</c>: the sports society / department code, «О», «С», «ЗСУ»…); blank = none. A CSV column
    /// mapped onto «ФСТ» arrives in <see cref="Fields"/>.</summary>
    public string SportsSociety { get; init; } = string.Empty;

    /// <summary>All non-blank coaches, already joined with ", ".</summary>
    public string Coach { get; init; } = string.Empty;

    public string Region { get; init; } = string.Empty;
    public string Club { get; init; } = string.Empty;
    public string Dussh { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;

    /// <summary>Chip number; blank when none (the file's "0"/empty is normalised to blank).</summary>
    public string Chip { get; init; } = string.Empty;

    /// <summary>The chip of each day the file gives one for (IOF StartList / ResultList: a <c>ControlCard</c> in the
    /// <c>Start</c> / <c>Result</c> of that <c>@raceNumber</c>); a day missing here takes <see cref="Chip"/>.</summary>
    public IReadOnlyDictionary<int, string> Chips { get; init; } = new Dictionary<int, string>();

    /// <summary>The chip on day <paramref name="dayNumber"/>: its own, else <see cref="Chip"/>.</summary>
    public string ChipOn(int dayNumber) => Chips.TryGetValue(dayNumber, out var chip) ? chip : Chip;

    /// <summary>The amount paid for each day the file gives one for (IOF: the <c>AssignedFee/PaidAmount</c> of a
    /// <c>Start</c> / <c>Result</c> with <c>@raceNumber</c>). <see cref="Payment"/> is then their total.</summary>
    public IReadOnlyDictionary<int, string> Payments { get; init; } = new Dictionary<int, string>();

    /// <summary>The payment of day <paramref name="dayNumber"/> (per-day payment mode): its own when the file pays per
    /// day, else <see cref="Payment"/>; blank = none.</summary>
    public string PaymentOn(int dayNumber) =>
        Payments.Count == 0 ? Payment : Payments.TryGetValue(dayNumber, out var paid) ? paid : string.Empty;

    /// <summary>«Підвищений внесок»: the file charges the entry a late fee (IOF <c>AssignedFee/Fee@type="Late"</c>). Only
    /// ever sets the flag — false is "no information".</summary>
    public bool PaysRaisedFee { get; init; }

    /// <summary>The days whose own start charges a late fee (a <c>Start</c> / <c>Result</c> with <c>@raceNumber</c>).</summary>
    public IReadOnlyList<int> RaisedFeeDays { get; init; } = [];

    /// <summary>The late fee on day <paramref name="dayNumber"/>: the entry's, or the day's own.</summary>
    public bool PaysRaisedFeeOn(int dayNumber) => PaysRaisedFee || RaisedFeeDays.Contains(dayNumber);

    /// <summary>Relay: the team number the runner runs for (Р-20); null when the file names no team number. Applied on
    /// the import's relay days only.</summary>
    public int? RelayTeamNumber { get; init; }

    /// <summary>Relay: the team name (used when the team is created, or to fill a blank name). With no
    /// <see cref="RelayTeamNumber"/> (UOF) the team is found by this exact name in the relay group on the day, else
    /// created without a number — the numbers are given later.</summary>
    public string RelayTeamName { get; init; } = string.Empty;

    /// <summary>Relay: the runner's leg; null ⇒ the team's next free leg (none free ⇒ on the team «без етапу»).</summary>
    public int? RelayLeg { get; init; }

    /// <summary>The start time of day (IOF StartList <c>Start/StartTime</c>: the clock in its own offset); written to
    /// <c>ParticipantDay.StartTime</c> on every day the row is entered on that has no time of its own in
    /// <see cref="StartTimes"/>. Null = none, and never clears a stored one.</summary>
    public TimeSpan? StartTime { get; init; }

    /// <summary>The start of each day the file gives one for (IOF StartList: a <c>Start</c> per <c>@raceNumber</c>); a day
    /// missing here takes <see cref="StartTime"/>.</summary>
    public IReadOnlyDictionary<int, TimeSpan> StartTimes { get; init; } = new Dictionary<int, TimeSpan>();

    /// <summary>The start on day <paramref name="dayNumber"/>: its own, else <see cref="StartTime"/>.</summary>
    public TimeSpan? StartTimeOn(int dayNumber) =>
        StartTimes.TryGetValue(dayNumber, out var time) ? time : StartTime;

    /// <summary>1-based day numbers the athlete runs (from ProgEvent). Empty means no days listed.</summary>
    public IReadOnlyList<int> DayNumbers { get; init; } = [];

    /// <summary>The days of <see cref="DayNumbers"/> the file marks as the runner's relay («3Е» in UOF ProgEvent): there
    /// the runner is in <see cref="RelayGroup"/> and runs for the team <see cref="RelayTeamName"/>.</summary>
    public IReadOnlyList<int> RelayDayNumbers { get; init; } = [];

    /// <summary>The relay group on <see cref="RelayDayNumbers"/> (UOF <c>GrupRel</c>, «МІКС12»); blank — no group on
    /// those days (the runner is entered there without one, to be sorted out by hand).</summary>
    public string RelayGroup { get; init; } = string.Empty;

    /// <summary>A UOF file of a relay event of its own names no relay day: the runner runs the relay (in
    /// <see cref="RelayGroup"/> = <see cref="Group"/>) on the days the import enters them on. The import sets those days
    /// as <see cref="RelayDayNumbers"/> before the rows reach the store; never sent over the network.</summary>
    [JsonIgnore]
    public bool RelayOnImportedDays { get; init; }

    /// <summary>The group the runner is in on the day: <see cref="RelayGroup"/> on a relay day, else <see cref="Group"/>.</summary>
    public string GroupOn(int dayNumber) => RelayDayNumbers.Contains(dayNumber) ? RelayGroup : Group;

    /// <summary>Additional-field values by field key, as read from the file (normalised by the import, Р-18/Р-19).
    /// A blank value is "no information" and never clears a stored one. Empty for UOF files.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();

    /// <summary>Every simple value of the record as written in an XML file, by element / attribute name (UOF
    /// <c>&lt;Pol&gt;</c>, IOF <c>sex</c>) — what an additional field is filled from by its import names. Empty for
    /// CSV/Excel. Resolved by the import; never sent over the network.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, string> Raw { get; init; } = new Dictionary<string, string>();

    /// <summary>The person's non-blank ids in an IOF file (<c>Person/Id</c>), in file order. The import takes the only one as
    /// <see cref="FsouCode"/>, of several the issuer chosen in the import window. Never sent over the network.</summary>
    [JsonIgnore]
    public IReadOnlyList<IofPersonId> PersonIds { get; init; } = [];
}

/// <summary>One <c>Person/Id</c> of an IOF file: its issuer (<c>@type</c>, blank = none given) and value.</summary>
public sealed record IofPersonId(string Type, string Value);
