using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Adds up an overall team standing (загальнокомандний залік) from the days' computed «Очки» — pure, no I/O. The page,
/// the documents, the assistant's <c>team_standings</c> and the online results all take the same result.
/// </summary>
public interface ITeamStandingsBuilder
{
    TeamStandingResult Build(TeamStanding standing, TeamStandingsData data);
}
