using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Results;

/// <summary>
/// The rankings of the day that hold more than one group's own teams («Заліки»), with every member's place in each —
/// filled by <see cref="DayResultsCalculator"/>. Empty on a day without them, where nothing about the results changes.
/// </summary>
internal sealed class CombinedRankings
{
    private readonly IReadOnlyDictionary<Guid, TeamRankingKey> _points;

    public CombinedRankings(EventDaySnapshot snapshot, DisciplineId dayDefault, IDisciplineStrategyProvider strategies)
    {
        var all = snapshot.TeamRankingGroups.Count == 0 ? [] : TeamRankingRules.Resolve(snapshot, dayDefault, strategies);
        All = all.Where(r => r.IsCombined).Select(r => new Combined(r)).ToList();
        _points = TeamRankingRules.PointsRankings(snapshot, all);
    }

    public IReadOnlyList<Combined> All { get; }

    /// <summary>The ranking the group's «Очки» are by; null = the group's plain results.</summary>
    public Combined? PointsRankingOf(Guid groupId)
    {
        var key = _points.TryGetValue(groupId, out var chosen) ? chosen : TeamRankingKey.OfGroup(groupId);
        return All.FirstOrDefault(r => r.Info.Key == key);
    }

    /// <summary>Writes the places into the results: the one in the own group's ranking (its teams and the added ones
    /// together) is the main place, the others are <see cref="ParticipantDayResult.ExtraPlaces"/>.</summary>
    public void Apply(IEnumerable<ParticipantDay> links, Dictionary<Guid, ParticipantDayResult> results)
    {
        if (All.Count == 0)
            return;
        foreach (var link in links)
        {
            if (link.GroupId is not { } groupId || !results.TryGetValue(link.Id, out var result))
                continue;
            var extra = new List<TeamRankingPlace>();
            foreach (var ranking in All)
            {
                if (!ranking.Places.TryGetValue(link.Id, out var place))
                    continue;
                if (ranking.Info.Key.GroupId == groupId)
                    result = result with { Place = place };
                else if (place is { } p)
                    extra.Add(new TeamRankingPlace(ranking.Info.Key, ranking.Info.Name, p,
                        ScoresPoints: _points.TryGetValue(groupId, out var points) && points == ranking.Info.Key));
            }
            results[link.Id] = extra.Count > 0 ? result with { ExtraPlaces = extra } : result;
        }
    }

    /// <summary>One ranking and the place of every member of its teams (null = not placed).</summary>
    public sealed class Combined(TeamRankingInfo info)
    {
        public TeamRankingInfo Info { get; } = info;

        public Dictionary<Guid, int?> Places { get; } = [];

        /// <summary>The ranking's runners with their result as it is placed here.</summary>
        public List<(Guid LinkId, ParticipantDayResult Result)> MembersOf(IReadOnlyDictionary<Guid, ParticipantDayResult> results) =>
            Places.Select(p => (p.Key, results[p.Key] with { Place = p.Value })).ToList();
    }
}
