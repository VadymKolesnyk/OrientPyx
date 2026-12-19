namespace OrientPyx.BusinessLogic.Models.Mop;

/// <summary>
/// The raw data of one day's MOP document, gathered by <c>ICompetitionEditorService.GetMopExportDataAsync</c> from the
/// computed results the protocols and the IOF export show. Entities keep their Guids — <c>MopBuilder</c> turns them into
/// MOP ids over the whole sets given here (every participant and group of the competition, every club and region), so
/// an id never depends on who is on the day.
/// </summary>
/// <param name="ControlCodes">The day's control codes (start and finish included) — the set the control ids are
/// assigned over.</param>
/// <param name="ParticipantIds">Every participant of the competition.</param>
/// <param name="GroupIds">Every group of the competition.</param>
/// <param name="Classes">The groups of the day, in the day's order.</param>
/// <param name="Runners">The day's runners in a group («без групи» is not sent).</param>
/// <param name="Teams">The day's relay teams.</param>
public sealed record MopExportData(
    MopEventData Event,
    IReadOnlyList<string> ControlCodes,
    IReadOnlyList<Guid> ParticipantIds,
    IReadOnlyList<Guid> GroupIds,
    IReadOnlyDictionary<Guid, string> Clubs,
    IReadOnlyDictionary<Guid, string> Regions,
    IReadOnlyList<MopClassData> Classes,
    IReadOnlyList<MopRunnerData> Runners,
    IReadOnlyList<MopTeamData> Teams)
{
    public static readonly MopExportData Empty = new(
        new MopEventData(string.Empty, string.Empty, DateOnly.MinValue, 1, 1, false),
        [], [], [], new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), [], [], []);
}

/// <summary>The competition and the day: its name and organiser, the day's date and number, how many days there are
/// and whether the day is closed (an unread runner is then DNS, not «not started yet»).</summary>
public sealed record MopEventData(string Name, string Organiser, DateOnly Date, int DayNumber, int DayCount, bool DayLocked);

/// <summary>A group of the day: its order and length, and the running controls of each leg (one list outside a relay)
/// in course order — repeats kept, start / finish and disabled controls left out.</summary>
public sealed record MopClassData(
    Guid GroupId, string Name, int Order, decimal? DistanceKm, IReadOnlyList<IReadOnlyList<string>> LegControls)
{
    /// <summary>A relay group (teams with legs) — MeOS's relay class, whose results the API gives per team.</summary>
    public bool Relay { get; init; }
}

/// <summary>
/// A runner of the day as the protocols compute them: a relay runner with their leg (start, time and status of the
/// leg), anyone else with their own result. <see cref="Start"/> is the clock time of the start (the resolved one after a
/// read-out, else the assigned one; a relay leg's own start); <see cref="RunningTime"/> the counted time of an OK run,
/// else finish − start when both are known. <see cref="Splits"/> are the course controls taken (empty without a
/// read-out); <see cref="Input"/> the total before this race (previous days / the team before the leg), null = none.
/// </summary>
public sealed record MopRunnerData(
    Guid ParticipantId,
    string Name,
    Guid GroupId,
    Guid? ClubId,
    Guid? RegionId,
    string Bib,
    string Chip,
    FinishStatus Status,
    bool OutOfCompetition,
    bool HasReadout,
    TimeSpan? Start,
    TimeSpan? RunningTime,
    IReadOnlyList<MopSplitData> Splits,
    MopInputData? Input = null)
{
    // What the MeOS-style API (get=result, lookup=competitor) shows besides the MOP document; MOP itself ignores it.

    /// <summary>The place: in the group (none «поза конкурсом»), a relay runner's on their leg.</summary>
    public int? Place { get; init; }

    /// <summary>«Бали» of a point-scoring format; null otherwise.</summary>
    public int? Score { get; init; }

    /// <summary>The fractional digits the result is shown with (<see cref="ShownTime"/>).</summary>
    public int TimeDecimals { get; init; }

    /// <summary>The clock time of the finish (a relay runner's leg finish); null without one.</summary>
    public TimeSpan? Finish { get; init; }

    /// <summary>The FSOU code (MeOS's external id); blank when none.</summary>
    public string ExternalId { get; init; } = string.Empty;

    /// <summary>The course as run, in order: every course control with its time from the start, null for a missed one
    /// (a free-order format: the counted punches). Empty without a read-out.</summary>
    public IReadOnlyList<MopCourseSplit> Course { get; init; } = [];
}

/// <summary>A course control taken: its code, how many times the course visited it before (0 = the first visit — MeOS's
/// repeated control id) and the running time from the start.</summary>
public sealed record MopSplitData(string Code, int Repeat, TimeSpan Elapsed);

/// <summary>A course control of a runner's course as run: its code, the visits to it before (0 = the first) and the time
/// from the start, null when it was missed.</summary>
public sealed record MopCourseSplit(string Code, int Repeat, TimeSpan? Elapsed);

/// <summary>The total before this race: the time and the status (MOP's <c>&lt;input it tstat&gt;</c>).</summary>
public sealed record MopInputData(TimeSpan Time, MopStatus Status);

/// <summary>A relay team of the day: its result (status, start of leg 1, team time) and its runner per leg (1…N, null =
/// nobody on the leg).</summary>
public sealed record MopTeamData(
    Guid TeamId,
    string Name,
    Guid GroupId,
    Guid? ClubId,
    Guid? RegionId,
    string Bib,
    FinishStatus Status,
    bool OutOfCompetition,
    bool AnyLegRead,
    TimeSpan? Start,
    TimeSpan? Time,
    IReadOnlyList<Guid?> Legs)
{
    /// <summary>The team's place in the group (the API's get=result); null when not placed.</summary>
    public int? Place { get; init; }

    /// <summary>The fractional digits the team time is shown with.</summary>
    public int TimeDecimals { get; init; }
}

/// <summary>
/// What a MOP document carries besides the data: the runner's one organisation (club or region, the other when blank —
/// as the IOF export), every course split after a read-out («усі спліти після зчитки», MeOS's «send complete card»),
/// the total of the previous days in <c>&lt;input&gt;</c> (individual groups), and the localized «День» that names one day of
/// several («Кубок — День 2»; blank = the competition's name alone).
/// </summary>
public sealed record MopOptions(
    IofOrganisationSource Organisation = IofOrganisationSource.Club,
    bool SplitsAfterReadout = true,
    bool PreviousDays = false,
    string DayLabel = "");
