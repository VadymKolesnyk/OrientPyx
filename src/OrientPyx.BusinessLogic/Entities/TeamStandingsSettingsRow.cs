namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// The competition's overall team standings (загальнокомандний залік), stored in the event database as a single row
/// holding <see cref="OrientPyx.BusinessLogic.Models.TeamStandingsSettings"/> as JSON — like the summary protocol's.
/// </summary>
public class TeamStandingsSettingsRow
{
    /// <summary>Singleton row — always 1.</summary>
    public int Id { get; set; } = 1;

    public string Json { get; set; } = string.Empty;
}
