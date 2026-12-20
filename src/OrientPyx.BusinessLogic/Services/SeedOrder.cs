using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// The running order of a seeded group: the unseeded start first by the ordinary draw, the seeded after them —
/// the weakest first, the best last (strictly by rating). Pure.
/// </summary>
public static class SeedOrder
{
    /// <param name="ratings">Rank per link id (smaller = stronger); members not in it are unrated.</param>
    /// <param name="count">How many of the best rated to seed; null = all rated.</param>
    public static IReadOnlyList<DrawParticipant> Arrange(
        IReadOnlyList<DrawParticipant> members,
        IReadOnlyDictionary<Guid, double> ratings,
        int? count,
        DrawSeparationField separation,
        Random random,
        bool considerPreviousDays)
    {
        var rated = members.Where(m => ratings.ContainsKey(m.LinkId)).ToList();
        // Equal ratings stand in a random order among themselves: shuffle, then a stable sort.
        for (var i = rated.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (rated[i], rated[j]) = (rated[j], rated[i]);
        }
        rated = rated.OrderBy(m => ratings[m.LinkId]).ToList();

        var seeded = rated.Take(Math.Clamp(count ?? rated.Count, 0, rated.Count)).ToList();
        var seededIds = seeded.Select(m => m.LinkId).ToHashSet();
        var rest = members.Where(m => !seededIds.Contains(m.LinkId)).ToList();

        var result = new List<DrawParticipant>(members.Count);
        result.AddRange(StartDrawService.DrawGroupOrder(rest, separation, random, considerPreviousDays));
        seeded.Reverse();
        result.AddRange(seeded);
        return result;
    }
}
