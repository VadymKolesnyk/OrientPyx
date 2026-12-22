using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Results;

/// <summary>
/// The day's team rankings from its snapshot — one reading for the results, «Заліки», the protocols and the readiness
/// check: every group whose format has them (<see cref="IDisciplineStrategy.UsesTeamRankings"/>) in the day's order, then
/// the additional ones. A group's teams count in another ranking only when they ran under its conditions.
/// </summary>
public static class TeamRankingRules
{
    public static IReadOnlyList<TeamRankingInfo> Resolve(
        EventDaySnapshot snapshot, DisciplineId dayDefault, IDisciplineStrategyProvider strategies)
    {
        var names = snapshot.Groups.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
        var startFinish = CourseCodes.StartFinishCodesOf(snapshot.ControlPoints);
        var disabled = CourseCodes.DisabledCodesOf(snapshot.ControlPoints);
        var order = new List<Guid>();
        var conditions = new Dictionary<Guid, Conditions>();
        foreach (var s in snapshot.GroupDaySettings.OrderBy(s => s.Order))
        {
            var strategy = strategies.For(s.DisciplineOverride ?? dayDefault);
            if (strategy.UsesTeamRankings && names.ContainsKey(s.GroupId) && conditions.TryAdd(s.GroupId, ConditionsOf(s, strategy, startFinish, disabled)))
                order.Add(s.GroupId);
        }
        if (order.Count == 0)
            return [];

        var added = snapshot.TeamRankingGroups
            .Where(r => conditions.ContainsKey(r.GroupId))
            .GroupBy(TeamRankingKey.Of)
            .ToDictionary(g => g.Key, g => g.Select(r => r.GroupId).ToHashSet());

        var result = new List<TeamRankingInfo>();
        foreach (var id in order)
        {
            var key = TeamRankingKey.OfGroup(id);
            var others = added.TryGetValue(key, out var set) ? order.Where(g => g != id && set.Contains(g)).ToList() : [];
            result.Add(Build(key, names[id], id, others, conditions));
        }
        foreach (var ranking in snapshot.TeamRankings.OrderBy(r => r.Order).ThenBy(r => r.Name, StringComparer.CurrentCulture))
        {
            var key = TeamRankingKey.Additional(ranking.Id);
            var groups = added.TryGetValue(key, out var set) ? order.Where(set.Contains).ToList() : [];
            result.Add(Build(key, ranking.Name, null, groups, conditions));
        }
        return result;
    }

    /// <summary>Per group the ranking its «Очки» are by, when it is not its own. A choice that no longer holds (the group
    /// does not count there) falls back to the group's own.</summary>
    public static IReadOnlyDictionary<Guid, TeamRankingKey> PointsRankings(
        EventDaySnapshot snapshot, IReadOnlyList<TeamRankingInfo> rankings)
    {
        var byKey = rankings.ToDictionary(r => r.Key);
        var result = new Dictionary<Guid, TeamRankingKey>();
        foreach (var row in snapshot.TeamRankingGroups.Where(r => r.ScoresPoints))
        {
            var key = TeamRankingKey.Of(row);
            if (key.GroupId != row.GroupId && byKey.TryGetValue(key, out var ranking) && ranking.GroupIds.Contains(row.GroupId))
                result.TryAdd(row.GroupId, key);
        }
        return result;
    }

    // A group's own ranking is measured by the group; an additional one by the conditions most of its groups share (the
    // first of them on a draw), so one odd group is the odd one, whatever its place in the list.
    private static TeamRankingInfo Build(
        TeamRankingKey key, string name, Guid? own, List<Guid> added, Dictionary<Guid, Conditions> conditions)
    {
        var counted = new List<Guid>();
        var rejected = new Dictionary<Guid, TeamRankingMismatch>();
        if (own is { } id)
            counted.Add(id);
        if (added.Count == 0)
            return new TeamRankingInfo(key, name, counted, rejected);

        var reference = own is { } o
            ? conditions[o]
            : added.GroupBy(g => conditions[g]).OrderByDescending(g => g.Count()).First().Key;
        foreach (var group in added)
        {
            var mismatch = Compare(reference, conditions[group]);
            if (mismatch == TeamRankingMismatch.None)
                counted.Add(group);
            else
                rejected[group] = mismatch;
        }
        return new TeamRankingInfo(key, name, counted, rejected);
    }

    // What the «Бали» of a group's teams depend on, as they are judged (defaults filled in, disabled controls out).
    private sealed record Conditions(
        DisciplineId Discipline, string Controls, int? TimeLimit, decimal? Penalty, double? MaxLate, double? Interval);

    private static Conditions ConditionsOf(
        GroupDaySettings s, IDisciplineStrategy strategy, HashSet<string> startFinish, HashSet<string> disabled)
    {
        var controls = string.Join(' ', CourseCodes.CourseControls(s.CourseOrder, startFinish, disabled)
            .Select(c => c.Trim().ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal));
        // Without a time limit neither the penalty nor «Макс. запізнення» applies.
        var limit = s.TimeLimitSeconds is > 0 ? s.TimeLimitSeconds : null;
        return new Conditions(strategy.Id, controls, limit,
            limit is null ? null : s.PenaltyPerMinute ?? strategy.DefaultPenaltyPerMinute,
            limit is null ? null : s.MaxLateSeconds ?? strategy.DefaultMaxLate?.TotalSeconds,
            TeamControls.IntervalOf(strategy, s)?.TotalSeconds);
    }

    private static TeamRankingMismatch Compare(Conditions a, Conditions b) =>
        (a.Discipline == b.Discipline ? 0 : TeamRankingMismatch.Discipline)
        | (a.Controls == b.Controls ? 0 : TeamRankingMismatch.Controls)
        | (a.TimeLimit == b.TimeLimit ? 0 : TeamRankingMismatch.TimeLimit)
        | (a.Penalty == b.Penalty || a.TimeLimit is null || b.TimeLimit is null ? 0 : TeamRankingMismatch.Penalty)
        | (a.MaxLate == b.MaxLate || a.TimeLimit is null || b.TimeLimit is null ? 0 : TeamRankingMismatch.MaxLate)
        | (a.Interval == b.Interval ? 0 : TeamRankingMismatch.PunchInterval);
}
