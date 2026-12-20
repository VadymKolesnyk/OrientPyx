using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// The handicap start («Гандикап»): the leader starts at the group's start, everybody else that many seconds later as
/// they lag behind in the total of the chosen earlier days. The assigned start drops the fraction of a second (a
/// deliberate, approved cut); the full lag is returned beside it. Pure.
/// </summary>
public static class PursuitDraw
{
    /// <summary>The members split by what the total says; no randomness.</summary>
    public sealed record Plan(
        IReadOnlyList<(DrawParticipant Member, TimeSpan Gap)> InPursuit,
        IReadOnlyList<(DrawParticipant Member, TimeSpan Gap)> Beyond,
        IReadOnlyList<DrawParticipant> NoTotal);

    public static Plan MakePlan(
        IReadOnlyList<DrawParticipant> members, IReadOnlyDictionary<Guid, DrawTotal> totals, PursuitOptions options)
    {
        var withTotal = members.Where(m => totals.ContainsKey(m.LinkId)).ToList();
        var gaps = new List<(DrawParticipant Member, TimeSpan Gap)>(withTotal.Count);
        if (withTotal.Count > 0)
        {
            if (options.Basis == DrawBasis.Time)
            {
                var min = withTotal.Min(m => totals[m.LinkId].Time!.Value);
                gaps.AddRange(withTotal.Select(m => (m, totals[m.LinkId].Time!.Value - min)));
            }
            else
            {
                var max = withTotal.Max(m => totals[m.LinkId].Points!.Value);
                gaps.AddRange(withTotal.Select(m => (m, TimeSpan.FromTicks(
                    (long)Math.Round((max - totals[m.LinkId].Points!.Value) * options.PointSeconds * TimeSpan.TicksPerSecond)))));
            }
        }

        return new Plan(
            gaps.Where(g => g.Gap <= options.MaxGap).ToList(),
            gaps.Where(g => g.Gap > options.MaxGap).ToList(),
            members.Where(m => !totals.ContainsKey(m.LinkId)).ToList());
    }

    /// <summary>The start with the fraction of a second cut off.</summary>
    public static TimeSpan CutSecond(TimeSpan t) => TimeSpan.FromTicks(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond);

    public static IReadOnlyList<PursuitAssignment> Assign(
        IReadOnlyList<DrawParticipant> members,
        IReadOnlyDictionary<Guid, DrawTotal> totals,
        PursuitOptions options,
        TimeSpan start,
        TimeSpan interval,
        Random random,
        DrawSeparationField separation,
        bool considerPreviousDays)
    {
        var plan = MakePlan(members, totals, options);
        var result = new List<PursuitAssignment>(members.Count);
        foreach (var (m, gap) in plan.InPursuit)
            result.Add(new PursuitAssignment(m.LinkId, start + CutSecond(gap), gap));

        var origin = start + options.RestartAfter;
        var slot = 0;
        void Put(DrawParticipant m, TimeSpan? gap)
        {
            var t = options.Rest == PursuitRestMode.Mass ? origin : origin + TimeSpan.FromTicks(interval.Ticks * slot);
            result.Add(new PursuitAssignment(m.LinkId, t, gap));
            slot++;
        }

        if (options.Rest == PursuitRestMode.DrawWithInterval)
        {
            var gapOf = plan.Beyond.ToDictionary(b => b.Member.LinkId, b => b.Gap);
            var all = plan.Beyond.Select(b => b.Member).Concat(plan.NoTotal).ToList();
            foreach (var m in StartDrawService.DrawGroupOrder(all, separation, random, considerPreviousDays))
                Put(m, gapOf.TryGetValue(m.LinkId, out var g) ? g : null);
        }
        else
        {
            foreach (var group in plan.Beyond.GroupBy(b => b.Gap).OrderBy(g => g.Key))
            {
                var tied = group.ToList();
                for (var i = tied.Count - 1; i > 0; i--)
                {
                    var j = random.Next(i + 1);
                    (tied[i], tied[j]) = (tied[j], tied[i]);
                }
                foreach (var (m, gap) in tied)
                    Put(m, gap);
            }
            foreach (var m in StartDrawService.DrawGroupOrder(plan.NoTotal, separation, random, considerPreviousDays))
                Put(m, null);
        }
        return result;
    }

    /// <summary>The first free start minute after the group: the later of the last pursuit start and the last restart slot, plus the interval.</summary>
    public static TimeSpan? FirstFree(Plan plan, PursuitOptions options, TimeSpan start, TimeSpan interval)
    {
        TimeSpan? free = null;
        if (plan.InPursuit.Count > 0)
            free = start + CutSecond(plan.InPursuit.Max(p => p.Gap)) + interval;
        var rest = plan.Beyond.Count + plan.NoTotal.Count;
        if (rest > 0)
        {
            var origin = start + options.RestartAfter;
            var f = options.Rest == PursuitRestMode.Mass
                ? origin + interval
                : origin + TimeSpan.FromTicks(interval.Ticks * rest);
            if (free is null || f > free)
                free = f;
        }
        return free;
    }
}
