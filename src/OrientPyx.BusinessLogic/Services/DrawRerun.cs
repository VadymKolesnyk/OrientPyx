using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// A draw on a day where runners have already finished: only the units without a start time are drawn, after the last
/// start their lane (or group) already has, so nobody's start — and with it their result — moves.
/// </summary>
public sealed class DrawRerun
{
    private readonly Dictionary<Guid, TimeSpan> _starts;

    public DrawRerun(DrawPrepData current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var members = current.Groups.SelectMany(g => g.Members).DistinctBy(m => m.LinkId).ToList();
        _starts = members.Where(m => m.StartTime is not null).ToDictionary(m => m.LinkId, m => m.StartTime!.Value);
        Missing = members.Where(m => m.StartTime is null).Select(m => m.LinkId).ToHashSet();
    }

    /// <summary>The units (link ids) with no start time yet.</summary>
    public IReadOnlySet<Guid> Missing { get; }

    /// <summary>The group with only its units that have no start time.</summary>
    public DrawGroup Only(DrawGroup group) =>
        group with { Members = group.Members.Where(m => Missing.Contains(m.LinkId)).ToList() };

    /// <summary>The first slot of the start grid (<paramref name="start"/> + N × <paramref name="interval"/>) after every
    /// start the groups already have; <paramref name="start"/> itself when they have none.</summary>
    public TimeSpan FirstFree(IEnumerable<DrawGroup> groups, TimeSpan start, TimeSpan interval)
    {
        var taken = groups.SelectMany(g => g.Members)
            .Where(m => _starts.ContainsKey(m.LinkId))
            .Select(m => _starts[m.LinkId])
            .ToList();
        if (taken.Count == 0 || taken.Max() < start)
            return start;
        if (interval <= TimeSpan.Zero)
            return taken.Max();
        var slots = (taken.Max() - start).Ticks / interval.Ticks + 1;
        return start + TimeSpan.FromTicks(slots * interval.Ticks);
    }
}
