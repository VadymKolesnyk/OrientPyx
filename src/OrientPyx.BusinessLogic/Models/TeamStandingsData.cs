using System.Globalization;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// What the team standings are computed from (<c>ICompetitionEditorService.GetTeamStandingsDataAsync</c>): each counted
/// day's groups with the results the protocols print (<c>ReadResultProtocolDataAsync</c>), the people with what makes
/// their scoring team, the groups and the officials. Nothing is recomputed here.
/// </summary>
public sealed record TeamStandingsData(
    IReadOnlyList<TeamStandingsDayData> Days,
    IReadOnlyList<TeamStandingsGroupInfo> Groups,
    IReadOnlyDictionary<Guid, TeamStandingsPerson> People,
    ProtocolOfficialsData Officials)
{
    public static TeamStandingsData Empty { get; } = new([], [], new Dictionary<Guid, TeamStandingsPerson>(), ProtocolOfficialsData.None);
}

/// <summary>A group of the competition: its id, name and order — by name, naturally («Ж12» before «Ж105»).</summary>
public sealed record TeamStandingsGroupInfo(Guid Id, string Name, int Order);

/// <summary>One day's results: the sections of the groups that run on it.</summary>
public sealed record TeamStandingsDayData(Guid DayId, int Number, DateTimeOffset? Date, IReadOnlyList<TeamStandingsSection> Sections);

/// <summary>
/// One group on one day. <see cref="Competitors"/> (the group's discipline that day) says what it gives: individual
/// results (<see cref="Individuals"/>), or team results (<see cref="Teams"/>: the relay teams of a
/// <see cref="CompetitorModel.TeamWithLegs"/> group, the teams of a <see cref="CompetitorModel.Team"/> rogaine).
/// </summary>
/// <param name="HasPointsRule">The group's results get «Очки» that day (a rule found the calculator's way, or a discipline
/// that gives them itself) — the standings warn about a counted group without.</param>
public sealed record TeamStandingsSection(
    Guid GroupId,
    string GroupName,
    CompetitorModel Competitors,
    bool HasPointsRule,
    IReadOnlyList<TeamStandingsEntry> Individuals,
    IReadOnlyList<TeamStandingsTeamEntry> Teams);

/// <summary>A participant's individual result in a group on a day.</summary>
public sealed record TeamStandingsEntry(Guid ParticipantId, int? Place, FinishStatus Status, decimal? Points, bool OutOfCompetition);

/// <summary>A team result (a relay team, a rogaine team) in a group on a day, with its members.</summary>
public sealed record TeamStandingsTeamEntry(
    string Name,
    int? Number,
    int? Place,
    decimal? Points,
    FinishStatus Status,
    bool OutOfCompetition,
    IReadOnlyList<Guid> Members);

/// <summary>A participant as the standings see them: the names, and what makes their scoring team.</summary>
public sealed record TeamStandingsPerson(
    Guid Id,
    string FullName,
    int? BirthYear,
    Guid? RegionId,
    string Region,
    Guid? ClubId,
    string Club,
    Guid? DusshId,
    string Dussh,
    int? TeamNumber,
    Sex? Sex)
{
    /// <summary>The participant's scoring team in a standing; null — no region (club, ДЮСШ): out of the standing.</summary>
    public TeamKey? TeamOf(TeamStanding standing)
    {
        var (id, name) = standing.TeamBy switch
        {
            TeamBy.Club => (ClubId, Club),
            TeamBy.Dussh => (DusshId, Dussh),
            _ => (RegionId, Region),
        };
        if (id is not { } entity || string.IsNullOrWhiteSpace(name))
            return null;
        return new TeamKey(entity, name.Trim(), standing.UseTeamNumber ? TeamNumber : null);
    }
}

/// <summary>A scoring team: the region (club, ДЮСШ) and, when the standing uses it, «№ команди» (null = no number, a team
/// of its own — not № 1).</summary>
public readonly record struct TeamKey(Guid EntityId, string Name, int? Number)
{
    /// <summary>The team's printed name: «м.Київ 8», «Сумська».</summary>
    public string Label => Number is { } n ? $"{Name} {n}" : Name;

    /// <summary>The team's stable key — online (<c>team_key</c>) and in the settings (<see cref="TeamStanding.OversizedInCompetition"/>):
    /// the region / club / ДЮСШ id and the team number («…-2»), only hex digits and dashes (safe in a PostgREST filter).</summary>
    public string Id =>
        EntityId.ToString("N", CultureInfo.InvariantCulture)
        + (Number is { } n ? "-" + n.ToString(CultureInfo.InvariantCulture) : string.Empty);

    // Equality is by the entity and the number; the name is the entity's.
    public bool Equals(TeamKey other) => EntityId == other.EntityId && Number == other.Number;

    public override int GetHashCode() => HashCode.Combine(EntityId, Number);
}
