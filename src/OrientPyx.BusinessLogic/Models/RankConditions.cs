namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The app-level conditions of the rank award (Додаток 90 до Кваліфікаційних норм ЄСКУ, спортивне орієнтування),
/// edited on «Розряди». On a station they are the host's (<c>IResultsAppData</c>).
/// </summary>
/// <param name="MinParticipants">Fewest placed runners (OK, not «поза конкурсом») a group needs to award any rank —
/// «не менше трьох … спортсменів, які показали кращі результати» (умови, п. 7). Default 3.</param>
/// <param name="MinRegionsMaster">Fewest distinct regions among a group's placed runners for «МСУ» in an individual
/// event — «не менше восьми областей» (умови, п. 2). Default 8. It never stops the other ranks.</param>
/// <param name="MinRegionsMasterRelay">The same for a relay and a team event (rogaine), over the runners of the placed
/// teams — «не менше шести областей … у командних спортивних змаганнях та естафеті». Default 6.</param>
/// <param name="CountForRank">How many of a group's first placed runners make up the course rank — «не більше 12»
/// (умови, п. 7). Default 12.</param>
public sealed record RankConditions(int MinParticipants, int MinRegionsMaster, int MinRegionsMasterRelay, int CountForRank)
{
    /// <summary>The conditions of Додаток 90, used until they are saved on «Розряди».</summary>
    public static RankConditions Default { get; } = new(3, 8, 6, 12);
}
