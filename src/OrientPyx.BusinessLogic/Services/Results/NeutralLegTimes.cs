using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Results;

/// <summary>
/// «Віднятий час на перегонах»: how much time a run's removed legs take off its result. Shared by the day calculator and the
/// read-out log (through <see cref="FinishEvaluator"/>) so both count a run the same way.
/// </summary>
internal static class NeutralLegTimes
{
    /// <summary>
    /// The time between the punches that end each removed leg on <paramref name="course"/> — the concrete order the run
    /// was judged against (the day's disabled controls in place, no start/finish boxes). Punches are placed on the course
    /// by the same alignment the splits use (<see cref="CourseMatcher.AlignOrder"/>). An end that is a «проблемний»
    /// control the runner has no punch of stretches the leg to the nearest punched control (45 → 52 with 52 gone counts
    /// 45 → 61). A leg an end of which has no time (a missed control — MP anyway) takes nothing off; overlapping stretches
    /// count once. A leg with a limit takes off at most that much, the rest counts; stretches run into one by a missing
    /// control add their limits up.
    /// </summary>
    public static NeutralDeduction Compute(
        IReadOnlyList<NeutralLeg> legs, IReadOnlyList<string> course, IReadOnlySet<string> disabledCodes,
        IReadOnlyList<ChipPunch> punches, DateTimeOffset? start, DateTimeOffset? finish)
    {
        if (legs.Count == 0 || start is null)
            return NeutralDeduction.None;

        // Position 0 = the start, 1…n = the course's controls, n + 1 = the finish.
        var n = course.Count;
        string CodeAt(int i) => i == 0 || i == n + 1 ? string.Empty : course[i - 1].Trim();

        var times = new DateTimeOffset?[n + 2];
        times[0] = start;
        times[n + 1] = finish;
        var assignment = CourseMatcher.AlignOrder(punches.Select(p => p.ControlCode).ToList(), course);
        for (var pi = 0; pi < punches.Count; pi++)
            if (assignment[pi] >= 0)
                times[assignment[pi] + 1] ??= punches[pi].Time;

        bool Disabled(int i) => i > 0 && i <= n && disabledCodes.Contains(CodeAt(i));

        var spans = new List<(int From, int To, TimeSpan? Limit)>();
        for (var i = 0; i <= n; i++)
        {
            if (legs.FirstOrDefault(l => l.Is(CodeAt(i), CodeAt(i + 1))) is not { } leg)
                continue;
            var from = i;
            var to = i + 1;
            while (times[from] is null && Disabled(from))
                from--;
            while (times[to] is null && Disabled(to))
                to++;
            if (times[from] is not null && times[to] is not null)
                spans.Add((from, to, leg.Limit));
        }
        if (spans.Count == 0)
            return NeutralDeduction.None;

        // Stretches that overlap or touch count once (45 → 52 and 52 → 61 with 52 gone are both 45 → 61). A limit is the
        // leg's own, so a limited stretch that only touches its neighbour stays apart from it.
        spans.Sort((a, b) => a.From != b.From ? a.From.CompareTo(b.From) : a.To.CompareTo(b.To));
        var merged = new List<(int From, int To, TimeSpan? Limit)> { spans[0] };
        foreach (var span in spans.Skip(1))
        {
            var last = merged[^1];
            if (span.From < last.To || (span.From == last.To && span.Limit is null && last.Limit is null))
                merged[^1] = (last.From, Math.Max(last.To, span.To), last.Limit + span.Limit);   // null (no limit) wins
            else
                merged.Add(span);
        }

        var taken = new List<NeutralLegTime>(merged.Count);
        var total = TimeSpan.Zero;
        foreach (var (from, to, limit) in merged)
        {
            var time = times[to]!.Value - times[from]!.Value;
            if (time <= TimeSpan.Zero)
                continue;
            var off = limit is { } most && most < time ? most : time;
            total += off;
            taken.Add(new NeutralLegTime(CodeAt(from), CodeAt(to), off, off < time ? time : null));
        }
        return taken.Count == 0 ? NeutralDeduction.None : new NeutralDeduction(total, taken);
    }
}
