using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Services.Results;

/// <summary>
/// Which controls a rogaine team scores — the one rule for the results (<see cref="RogaineStrategy"/>) and for every
/// splits view. A control counts when every counted member punched it and, with a punch interval set, when one punch of
/// each member can be picked so that the first and the last are no further apart than the interval («не більше 1 хв»,
/// Правила, розд. XII, п. 11). A punch the chip kept no time for cannot be checked and is not held against the team.
/// </summary>
public static class TeamControls
{
    /// <summary>One member's punches on the allowed controls: code → the times of every punch (null = no time).</summary>
    public static Dictionary<string, List<DateTimeOffset?>> PunchesOf(IEnumerable<ChipPunch> punches, IEnumerable<string> allowed)
    {
        var codes = new HashSet<string>(allowed.Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, List<DateTimeOffset?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var punch in punches)
        {
            var code = punch.ControlCode.Trim();
            if (code.Length == 0 || !codes.Contains(code))
                continue;
            if (!result.TryGetValue(code, out var times))
                result[code] = times = [];
            times.Add(punch.Time);
        }
        return result;
    }

    /// <summary>The group's punch interval: its own (0 = not checked), else the discipline's default; null = not checked.</summary>
    public static TimeSpan? IntervalOf(IDisciplineStrategy strategy, GroupDaySettings? settings) =>
        settings?.PunchIntervalSeconds is { } seconds
            ? seconds > 0 ? TimeSpan.FromSeconds(seconds) : null
            : strategy.DefaultPunchInterval;

    /// <param name="members">The members whose punches count («поза конкурсом» already left out).</param>
    /// <returns>The scored controls, and those every member punched but too far apart — with the smallest spread.</returns>
    public static (HashSet<string> Scored, Dictionary<string, TeamPunchGap> TooFar) Of(
        IReadOnlyList<IReadOnlyDictionary<string, List<DateTimeOffset?>>> members, TimeSpan? interval)
    {
        var scored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tooFar = new Dictionary<string, TeamPunchGap>(StringComparer.OrdinalIgnoreCase);
        if (members.Count == 0)
            return (scored, tooFar);

        foreach (var code in members[0].Keys)
        {
            if (!members.All(m => m.ContainsKey(code)))
                continue;
            if (interval is { } limit && Spread(members.Select(m => m[code])) is { } gap && gap > limit)
                tooFar[code] = new TeamPunchGap(gap, limit);
            else
                scored.Add(code);
        }
        return (scored, tooFar);
    }

    // The smallest first-to-last spread over one punch of each member, in whole seconds as the times are shown; null when
    // fewer than two members have a checkable (timed) punch.
    private static TimeSpan? Spread(IEnumerable<List<DateTimeOffset?>> members)
    {
        var timed = members
            .Where(times => times.All(t => t is not null))
            .Select(times => times.Select(t => Seconds(t!.Value)).ToList())
            .ToList();
        if (timed.Count < 2)
            return null;

        long? best = null;
        // The best choice starts at some punch: from each, the nearest later (or equal) punch of every member.
        foreach (var first in timed.SelectMany(times => times))
        {
            long last = first;
            var possible = true;
            foreach (var times in timed)
            {
                var later = times.Where(t => t >= first).DefaultIfEmpty(long.MaxValue).Min();
                if (later == long.MaxValue)
                {
                    possible = false;
                    break;
                }
                last = Math.Max(last, later);
            }
            if (possible && (best is null || last - first < best))
                best = last - first;
        }
        return best is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
    }

    private static long Seconds(DateTimeOffset time) => time.UtcTicks / TimeSpan.TicksPerSecond;

    /// <summary>Marks on a member's splits the controls the team lost to the punch interval.</summary>
    public static SplitsView Mark(SplitsView view, IReadOnlyDictionary<string, TeamPunchGap>? tooFar)
    {
        if (tooFar is null || tooFar.Count == 0)
            return view;
        return view with
        {
            Passage = view.Passage
                .Select(p => p.OnCourse && tooFar.TryGetValue(p.Code.Trim(), out var gap) ? p with { TeamGap = gap } : p)
                .ToList(),
            Expected = view.Expected
                .Select(c => tooFar.TryGetValue(c.Code.Trim(), out var gap) ? c with { TeamGap = gap } : c)
                .ToList()
        };
    }
}
