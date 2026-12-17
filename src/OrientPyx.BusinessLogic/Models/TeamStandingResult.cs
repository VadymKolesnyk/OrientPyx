using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// A computed team standing (<c>ITeamStandingsBuilder.Build</c>) — what the page, both documents, the assistant and the
/// online results show: the teams in protocol order (placed ones by place, then those without a counted point, with no
/// place), each with its day sums, its members' results and its team results; the team results whose members come from
/// different scoring teams («збірні»); the warnings.
/// </summary>
public sealed record TeamStandingResult(
    IReadOnlyList<TeamStandingColumnDay> Days,
    IReadOnlyList<TeamStandingTeam> Teams,
    IReadOnlyList<TeamStandingMixedTeam> MixedTeams,
    IReadOnlyList<TeamStandingWarning> Warnings)
{
    public static TeamStandingResult Empty { get; } = new([], [], [], []);
}

/// <summary>A counted day, in column order.</summary>
public sealed record TeamStandingColumnDay(Guid DayId, int Number, DateTimeOffset? Date);

/// <summary>A scoring team: its place (null — no counted point, or out of competition), total, sum per column day,
/// members and team results. <see cref="OutOfCompetition"/> — more members than the standing allows
/// (<see cref="TeamStanding.MaxMembers"/>) and not kept in: listed by its total, with no place.</summary>
public sealed record TeamStandingTeam(
    TeamKey Key,
    int? Place,
    decimal Total,
    IReadOnlyList<decimal> DayTotals,
    IReadOnlyList<TeamStandingMember> Members,
    IReadOnlyList<TeamStandingTeamResult> TeamResults,
    bool OutOfCompetition = false)
{
    public string Name => Key.Label;
}

/// <summary>A member of a team with their result per column day (null — none in the standing's groups).</summary>
public sealed record TeamStandingMember(Guid ParticipantId, string FullName, int? BirthYear, IReadOnlyList<TeamStandingCell?> Days)
{
    /// <summary>The member's counted points over the days.</summary>
    public decimal CountedPoints => Days.Where(d => d is { Counted: true }).Sum(d => d!.Points ?? 0);
}

/// <summary>A member's result on a day: the group, the place (or status), the points and whether they count for the team.
/// <see cref="TeamShare"/> — the member ran a team result (a relay, a team rogaine): the group, place and status are the
/// team's, the points the member's equal share of the team's points (none for a «збірна» or a team result that gives
/// nothing), counted when the team result is.</summary>
public sealed record TeamStandingCell(
    string Group, int? Place, FinishStatus Status, decimal? Points, bool OutOfCompetition, bool Counted, bool TeamShare = false);

/// <summary>A team result of a scoring team on a day (a relay team, a rogaine team) and whether it counts.</summary>
public sealed record TeamStandingTeamResult(
    Guid DayId,
    CompetitorModel Competitors,
    string Group,
    string Name,
    int? Number,
    int? Place,
    decimal Points,
    bool Counted);

/// <summary>A team result whose members are not all of one scoring team: it gives the standing nothing. <see cref="Teams"/>
/// lists the members' teams («—» for a member with none).</summary>
public sealed record TeamStandingMixedTeam(
    Guid DayId,
    CompetitorModel Competitors,
    string Group,
    string Name,
    int? Number,
    int? Place,
    decimal? Points,
    IReadOnlyList<string> Teams);

/// <summary>What the standing warns about (nothing blocks it).</summary>
public enum TeamStandingWarningKind
{
    /// <summary>A counted group gets no «Очки» on a counted day: <see cref="TeamStandingWarning.Subject"/> = the group.</summary>
    GroupWithoutRule,

    /// <summary>A team has more members than <see cref="TeamStanding.MaxMembers"/>: the subject = the team,
    /// <see cref="TeamStandingWarning.Count"/> = its members. It is out of competition unless kept in
    /// (<see cref="TeamStanding.OversizedInCompetition"/>).</summary>
    TooManyMembers
}

/// <summary>One warning: the kind, what it is about, the day (0 = none), a count and — for a team — its
/// <see cref="TeamKey.Id"/>.</summary>
public sealed record TeamStandingWarning(TeamStandingWarningKind Kind, string Subject, int DayNumber = 0, int Count = 0, string TeamId = "");
