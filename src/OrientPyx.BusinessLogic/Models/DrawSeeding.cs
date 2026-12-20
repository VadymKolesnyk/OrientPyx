namespace OrientPyx.BusinessLogic.Models;

/// <summary>How a group's start order is made on the classic draw page («Спосіб»).</summary>
public enum DrawMethod
{
    /// <summary>The ordinary draw (random order, separation, previous days) — the default.</summary>
    Draw = 0,

    /// <summary>Seeding («Посів»): the best by a rating start last, strictly in rating order.</summary>
    Seeded = 1,

    /// <summary>Handicap / pursuit («Гандикап»): the start is the group's start plus the lag behind the leader.</summary>
    Pursuit = 2,
}

/// <summary>What a total over the chosen earlier days is built from.</summary>
public enum DrawBasis
{
    /// <summary>The sum of the ranking times of the days.</summary>
    Time = 0,

    /// <summary>The sum of the «Очки» of the days (a missed day = 0).</summary>
    Points = 1,
}

/// <summary>Where a seeding rating comes from.</summary>
public enum SeedSource
{
    /// <summary>The place on the day with the greatest number below the drawn day (the chosen days are ignored).</summary>
    PreviousDayPlace = 0,

    /// <summary>The place by the total of the chosen days, by time or by points (<see cref="DrawBasis"/>).</summary>
    DaysPlace = 1,

    /// <summary>The sum of the «Очки» of the chosen days (more = stronger).</summary>
    PointsSum = 2,

    /// <summary>A number-kind participant field.</summary>
    Field = 3,
}

/// <summary>How the runners who do not start in the pursuit (beyond the maximum lag, or without a total) start.</summary>
public enum PursuitRestMode
{
    /// <summary>A start every interval: those beyond the maximum by their total, then those without a total drawn.</summary>
    MinuteBySum = 0,

    /// <summary>All at once.</summary>
    Mass = 1,

    /// <summary>Everybody drawn together (separation, previous days), a start every interval.</summary>
    DrawWithInterval = 2,
}

/// <summary>The seeding part of a draw page's stored state (shared choice of days and basis for the pursuit too).</summary>
public sealed class SeedingSettings
{
    public SeedSource Source { get; set; } = SeedSource.PreviousDayPlace;

    /// <summary>The chosen earlier days (the checkboxes), used by the days place, the points sum and the pursuit.</summary>
    public List<Guid> DayIds { get; set; } = [];

    public DrawBasis Basis { get; set; } = DrawBasis.Time;

    /// <summary>The number-kind participant field's key (source <see cref="SeedSource.Field"/>).</summary>
    public string FieldKey { get; set; } = string.Empty;

    /// <summary>For the field source: a bigger value is a stronger runner.</summary>
    public bool HigherIsStronger { get; set; } = true;

    /// <summary>How many to seed; null = everyone with a rating.</summary>
    public int? Count { get; set; }
}

/// <summary>The pursuit part of a draw page's stored state (the days and the basis are <see cref="SeedingSettings"/>').</summary>
public sealed class PursuitSettings
{
    /// <summary>Points mode: how many seconds one point of lag is worth.</summary>
    public decimal PointSeconds { get; set; } = 1;

    /// <summary>"hh:mm:ss" — the largest lag that still starts in the pursuit.</summary>
    public string MaxGap { get; set; } = "00:30:00";

    /// <summary>"hh:mm:ss" after the group's start — when the runners outside the pursuit start.</summary>
    public string RestartAfter { get; set; } = "00:31:00";

    public PursuitRestMode Rest { get; set; } = PursuitRestMode.MinuteBySum;
}

/// <summary>The pursuit rules as the algorithm takes them.</summary>
public sealed record PursuitOptions(
    DrawBasis Basis,
    decimal PointSeconds,
    TimeSpan MaxGap,
    TimeSpan RestartAfter,
    PursuitRestMode Rest);

/// <summary>One participant's result on one earlier day, as far as the draw cares.</summary>
public sealed record DrawDayStanding(Guid GroupId, FinishStatus Status, TimeSpan? RankingTime, decimal? Points, int? Place);

/// <summary>
/// What a seeding or a pursuit is built on: the results of the chosen earlier days per participant and day, the
/// value of a number field, and which day is «the previous one». Read by
/// <c>ICompetitionEditorService.GetDrawStandingsAsync</c>.
/// </summary>
public sealed record DrawStandings(
    IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, DrawDayStanding>> Days,
    IReadOnlyDictionary<Guid, decimal> Fields,
    Guid? PreviousDayId)
{
    public static readonly DrawStandings Empty = new(
        new Dictionary<Guid, IReadOnlyDictionary<Guid, DrawDayStanding>>(), new Dictionary<Guid, decimal>(), null);

    /// <summary>The participant's result on a day, in the given group only; null when absent or in another group.</summary>
    public DrawDayStanding? Get(Guid participantId, Guid dayId, Guid groupId) =>
        Days.TryGetValue(participantId, out var byDay) && byDay.TryGetValue(dayId, out var s) && s.GroupId == groupId
            ? s
            : null;
}

/// <summary>A rating: <see cref="Rank"/> orders (smaller = stronger), <see cref="Label"/> is shown on the page.</summary>
public readonly record struct DrawRating(double Rank, string Label);

/// <summary>A total over the chosen days: the time (time basis) or the points (points basis).</summary>
public readonly record struct DrawTotal(TimeSpan? Time, decimal? Points);

/// <summary>One pursuit start: the whole-second start and the full lag (null = no total).</summary>
public readonly record struct PursuitAssignment(Guid LinkId, TimeSpan Start, TimeSpan? Gap);
