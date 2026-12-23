namespace OrientPyx.BusinessLogic.Models;

/// <summary>How bad a readiness problem is: an error makes a result wrong (or there is none), a warning may be fine, a
/// reminder is no problem at all (something set by hand that is worth remembering).</summary>
public enum ReadinessSeverity
{
    Error,
    Warning,
    /// <summary>A reminder — nothing is wrong; it does not count as a problem anywhere.</summary>
    Info
}

/// <summary>What a readiness check found (one value per check; <see cref="ReadinessRules.SeverityOf"/> gives its level).</summary>
public enum ReadinessKind
{
    NoGroup,
    NoChip,
    DuplicateChip,
    ChipTooSmall,
    BirthYearOutOfGroup,
    SexOutOfGroup,
    RequiredFieldEmpty,
    InvalidFieldValue,
    DuplicateNumber,
    NoStartTime,
    GroupWithoutStarts,
    DayWithoutStarts,
    RelayNoMassStart,
    GroupWithoutCourse,
    UnknownCourseCodes,
    InvalidCoursePattern,
    RelayLegWithoutVariant,
    UnknownDiscipline,
    RelayLegCourse,
    RelayRunnerWithoutLeg,
    RelayTeamIncomplete,
    RelayTeamWithoutNumber,
    NumberVariantWrongGroup,
    NumberWithoutVariant,

    /// <summary>A relay / rogaine team of a group counted in a team standing whose members are of different scoring
    /// teams: its result gives the standing nothing.</summary>
    MixedScoringTeam,

    /// <summary>A scoring team of a standing has more members than its «Макс. учасників у команді».</summary>
    ScoringTeamTooLarge,

    /// <summary>A veterans' relay team whose runners' ages add up to less than the group's «Мін. сума віку».</summary>
    RelayAgeSumTooLow,

    /// <summary>A mixed relay team («МІКС») with no woman on its legs, or a mixed rogaine team with none.</summary>
    RelayWithoutWoman,

    /// <summary>A mixed rogaine team with no man.</summary>
    TeamWithoutMan,

    /// <summary>A rogaine team of other than 2–3 runners.</summary>
    TeamSize,

    /// <summary>A rogaine of 12 hours or longer and nobody of 18 or older in the team.</summary>
    TeamWithoutAdult,

    /// <summary>A rogaine runner younger than 16.</summary>
    RunnerUnder16,

    /// <summary>A group added to a team ranking («Заліки») ran under other conditions: its teams do not count there.</summary>
    TeamRankingConditions,

    /// <summary>A «знятий перегін» of a group that its course(s) no longer have: it takes nothing off.</summary>
    NeutralLegNotOnCourse,

    /// <summary>A group scores control points and every КП of the day is worth nothing: everybody gets 0 points.</summary>
    ControlPointsWithoutPoints,

    /// <summary>A group that scores control points has no «Контр. час»: nobody is ever late.</summary>
    GroupWithoutTimeLimit,

    /// <summary>A rogaine runner in no team: only teams are ranked.</summary>
    RunnerWithoutTeam,

    /// <summary>The day has «поправка часу станцій»: a reminder of what is entered (nothing is detected).</summary>
    ClockOffsetsActive
}

/// <summary>Where a problem is fixed — the page «Перейти» opens. Declared in the order the list shows them.</summary>
public enum ReadinessTarget
{
    Day,
    ControlPoints,
    Draw,
    MassStart,
    Group,
    Participant,
    RelayTeam,
    TeamRankings,
    NumberVariants,
    TeamStandings
}

/// <summary>Which cell of the target row holds the problem (an intent — the page maps it onto its column).</summary>
public enum ReadinessField
{
    None,
    Number,
    Group,
    Chip,
    BirthDate,
    StartTime,
    CustomField,
    CourseOrder,
    Discipline,
    TimeLimit
}

/// <summary>
/// One problem of the day's data. BusinessLogic does not localize: the text is <see cref="MessageKey"/> formatted with
/// <see cref="Args"/> (strings, numbers in the invariant culture) — where possible the key a cell's tooltip already uses.
/// The ids say which row to show (<see cref="Target"/> picks the page).
/// </summary>
public sealed record ReadinessIssue(ReadinessKind Kind, ReadinessTarget Target, string MessageKey, IReadOnlyList<string> Args)
{
    public ReadinessSeverity Severity => ReadinessRules.SeverityOf(Kind);

    /// <summary>Who / what: the participant's name, the group («Ч21», «Ч21 · A» for one of its courses), the team; blank
    /// for the day itself.</summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>The participant's / team's number; blank when none.</summary>
    public string Number { get; init; } = string.Empty;

    public string GroupName { get; init; } = string.Empty;

    /// <summary>The group's place on the day (<c>GroupDaySettings.Order</c>), for sorting; <see cref="int.MaxValue"/>
    /// without a group.</summary>
    public int GroupOrder { get; init; } = int.MaxValue;

    public Guid? DayId { get; init; }
    public Guid? LinkId { get; init; }
    public Guid? ParticipantId { get; init; }
    public Guid? GroupId { get; init; }
    public Guid? GroupSettingsId { get; init; }
    public Guid? TeamId { get; init; }

    /// <summary>The team runs legs (a relay); false for a rogaine team — which «Команди» to open.</summary>
    public bool TeamHasLegs { get; init; } = true;

    /// <summary>«Варіанти за номерами»: the row's number and leg.</summary>
    public int? TeamNumber { get; init; }
    public int? Leg { get; init; }

    public ReadinessField Field { get; init; }

    /// <summary>The additional field's key (<see cref="ReadinessField.CustomField"/>); blank otherwise.</summary>
    public string FieldKey { get; init; } = string.Empty;

    /// <summary>A key stable across reloads (the list keeps its selection by it).</summary>
    public string Key => string.Join('|', Kind, LinkId ?? GroupSettingsId ?? TeamId ?? DayId, FieldKey, TeamNumber, Leg, Subject);
}

/// <summary>Every problem of one day, errors first, reminders last (<see cref="Errors"/> / <see cref="Warnings"/> /
/// <see cref="Infos"/> count them; reminders are not problems).</summary>
public sealed record DayReadiness(Guid DayId, int DayNumber, IReadOnlyList<ReadinessIssue> Issues)
{
    public static DayReadiness Empty { get; } = new(Guid.Empty, 0, []);

    /// <summary>Somebody is on the day. With nobody there is nothing to check yet, so no problems does not mean «ready».</summary>
    public bool HasParticipants { get; init; }

    public int Errors => Issues.Count(i => i.Severity == ReadinessSeverity.Error);

    public int Warnings => Issues.Count(i => i.Severity == ReadinessSeverity.Warning);

    public int Infos => Issues.Count(i => i.Severity == ReadinessSeverity.Info);
}

/// <summary>The level of each check, in one place.</summary>
public static class ReadinessRules
{
    public static ReadinessSeverity SeverityOf(ReadinessKind kind) => kind switch
    {
        ReadinessKind.NoGroup
            or ReadinessKind.DuplicateChip
            or ReadinessKind.RequiredFieldEmpty
            or ReadinessKind.GroupWithoutCourse
            or ReadinessKind.UnknownCourseCodes
            or ReadinessKind.InvalidCoursePattern
            or ReadinessKind.RelayLegWithoutVariant
            or ReadinessKind.UnknownDiscipline
            or ReadinessKind.RelayLegCourse
            or ReadinessKind.RelayRunnerWithoutLeg
            or ReadinessKind.TeamRankingConditions => ReadinessSeverity.Error,
        ReadinessKind.ClockOffsetsActive => ReadinessSeverity.Info,
        _ => ReadinessSeverity.Warning
    };
}
