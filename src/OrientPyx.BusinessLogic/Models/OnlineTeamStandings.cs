namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The team standings published online — the ones with «Публікувати онлайн» (<see cref="TeamStanding.PublishOnline"/>),
/// each added up over all its counted days, as the standings page shows them. Built by
/// <see cref="Interfaces.ICompetitionEditorService.GetOnlineTeamStandingsAsync"/>, carried by
/// <see cref="OnlineResultsSnapshot.TeamStandings"/> and written to the <c>team_standings</c> table (<c>docs/online-snapshot.md</c>).
/// </summary>
public sealed record OnlineTeamStandings(IReadOnlyList<OnlineTeamStanding> Standings)
{
    /// <summary>Nothing published: no standing has «Публікувати онлайн» (its rows go from the site).</summary>
    public static readonly OnlineTeamStandings Empty = new([]);
}

/// <summary>One published standing: its id and name, the numbers of its counted days (the columns of
/// <see cref="OnlineTeamStandingRow.Days"/>) and its teams in place order.</summary>
public sealed record OnlineTeamStanding(Guid Id, string Name, IReadOnlyList<int> DayNumbers, IReadOnlyList<OnlineTeamStandingRow> Teams);

/// <summary>One team of a published standing: its stable key (<see cref="TeamKey.Id"/>), printed name, place (null — no
/// counted point, or out of competition), total, sum per counted day and whether it is out of competition (a team over
/// the standing's «Макс. учасників у команді»).</summary>
public sealed record OnlineTeamStandingRow(
    string Key, string Team, int? Place, decimal Total, IReadOnlyList<decimal> Days, bool OutOfCompetition = false)
{
    /// <summary>The team's key online (<see cref="TeamKey.Id"/>).</summary>
    public static string KeyOf(TeamKey key) => key.Id;
}
