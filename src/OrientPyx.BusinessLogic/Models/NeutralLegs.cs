using System.Globalization;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// A leg whose time is taken out of the result («віднятий час на перегонах», <c>GroupDaySettings.NeutralLegs</c>): from one control
/// to the next, by code. An empty <see cref="From"/> is the start, an empty <see cref="To"/> the finish. The controls stay
/// required; only the time between their punches is not counted. With a <see cref="Limit"/> at most that much is taken
/// out and the rest of the leg counts (a road crossing at a traffic light: up to 1:00 is free, 1:29 costs 0:29);
/// null = the whole leg.
/// </summary>
public sealed record NeutralLeg(string From, string To, TimeSpan? Limit = null)
{
    /// <summary>True when the leg runs from the start (to the first control).</summary>
    public bool FromStart => From.Length == 0;

    /// <summary>True when the leg runs to the finish (from the last control).</summary>
    public bool ToFinish => To.Length == 0;

    /// <summary>True when this is the leg from <paramref name="from"/> to <paramref name="to"/> (codes trimmed, case-insensitive).</summary>
    public bool Is(string from, string to) =>
        string.Equals(From, from.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(To, to.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A time actually taken out of one run: between the punches of <see cref="From"/> and <see cref="To"/> (empty = the
/// start / the finish) — the leg as set, or stretched over a «проблемний» control the runner has no punch of.
/// <see cref="Whole"/> is the time the runner spent there when the leg's limit cut the deduction (<see cref="Time"/> is
/// then the limit and the rest counts); null when the whole stretch was taken out.
/// </summary>
public sealed record NeutralLegTime(string From, string To, TimeSpan Time, TimeSpan? Whole = null);

/// <summary>
/// A passage row inside a taken-off stretch: how much of its time (from the previous timed row) was taken out, and how
/// much still counts because the leg's limit was used up — zero for a leg taken out whole.
/// </summary>
public readonly record struct NeutralRow(TimeSpan Taken, TimeSpan Counted)
{
    /// <summary>True when only a part of the row's time was taken out.</summary>
    public bool IsPartial => Counted > TimeSpan.Zero;
}

/// <summary>What a run's removed legs took off its time: the total and each stretch.</summary>
public sealed record NeutralDeduction(TimeSpan Total, IReadOnlyList<NeutralLegTime> Legs)
{
    /// <summary>Nothing taken off.</summary>
    public static readonly NeutralDeduction None = new(TimeSpan.Zero, []);

    /// <summary>True when some time was taken off.</summary>
    public bool Any => Total > TimeSpan.Zero;

    /// <summary><paramref name="time"/> without the removed legs — unchanged when they would leave nothing (a read-out
    /// whose punches predate its start).</summary>
    public TimeSpan Apply(TimeSpan time) => Any && Total < time ? time - Total : time;
}

/// <summary>
/// One leg of a group's course as the «Віднятий час на перегонах» window lists it: its ends by code (empty = start / finish), their
/// positions in the course (0 = the start, the control's number, count + 1 = the finish) when the group has one plain
/// course, else null, and the scatter / relay variants it occurs in (empty for the group's own course).
/// <see cref="Limit"/> — a removed leg's <see cref="NeutralLeg.Limit"/>, for the texts naming it.
/// </summary>
public sealed record CourseLeg(
    string From, string To, int? FromNumber, int? ToNumber, IReadOnlyList<string> Variants, TimeSpan? Limit = null);

/// <summary>
/// One group of the day in the «Віднятий час на перегонах» window: <see cref="Legs"/> — the legs its course(s) have (empty for a
/// course with any-of blocks), <see cref="Removed"/> — the legs taken out now (one no longer on the course included),
/// <see cref="HasLegs"/> — false for a free-order format (rogaine, score), which has no legs to take out.
/// </summary>
public sealed record NeutralLegsGroup(
    Guid GroupId, string Name, bool HasLegs, IReadOnlyList<CourseLeg> Legs, IReadOnlyList<NeutralLeg> Removed);

/// <summary>Reads and writes <c>GroupDaySettings.NeutralLegs</c> and lists the legs of a course.</summary>
public static class NeutralLegList
{
    private const char Arrow = '>';
    private const char LimitMark = '@';

    /// <summary>
    /// The legs stored in <paramref name="text"/>: tokens «45>52», «>31» (from the start), «61>» (to the finish) separated
    /// by white space, each with an optional limit in seconds — «45>52@60»; a token without «>» or with both ends empty is
    /// skipped, a repeat kept once.
    /// </summary>
    public static IReadOnlyList<NeutralLeg> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var legs = new List<NeutralLeg>();
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var at = token.IndexOf(Arrow);
            if (at < 0)
                continue;
            var to = token[(at + 1)..];
            TimeSpan? limit = null;
            if (to.LastIndexOf(LimitMark) is var mark && mark >= 0)
            {
                if (int.TryParse(to[(mark + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                    limit = TimeSpan.FromSeconds(seconds);
                to = to[..mark];
            }
            var leg = new NeutralLeg(token[..at].Trim(), to.Trim(), limit);
            if ((leg.From.Length > 0 || leg.To.Length > 0) && !legs.Any(l => l.Is(leg.From, leg.To)))
                legs.Add(leg);
        }
        return legs;
    }

    /// <summary>The stored form of <paramref name="legs"/> (see <see cref="Parse"/>); blank for none.</summary>
    public static string Format(IEnumerable<NeutralLeg> legs)
    {
        var kept = new List<NeutralLeg>();
        foreach (var leg in legs)
        {
            var clean = leg with { From = leg.From.Trim(), To = leg.To.Trim() };
            if ((clean.From.Length > 0 || clean.To.Length > 0) && !kept.Any(l => l.Is(clean.From, clean.To)))
                kept.Add(clean);
        }
        return string.Join(' ', kept.Select(l => $"{l.From}{Arrow}{l.To}{LimitToken(l)}"));
    }

    /// <summary>A leg as the assistant reads and writes it: «45>52», «S>31», «61>F», with a limit «45>52@60» (seconds).</summary>
    public static string Token(NeutralLeg leg) =>
        $"{(leg.From.Length == 0 ? "S" : leg.From)}{Arrow}{(leg.To.Length == 0 ? "F" : leg.To)}{LimitToken(leg)}";

    private static string LimitToken(NeutralLeg leg) =>
        leg.Limit is { } limit
            ? LimitMark + ((long)limit.TotalSeconds).ToString(CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>
    /// Reads a typed limit, «хв:сс» or «г:хв:сс»; blank = no limit (null). False for anything else: a zero, a fraction, and a
    /// bare number, which could mean minutes as well as seconds, or an unfinished group («10:0» — 1:00 typed without the colon).
    /// </summary>
    public static bool TryParseLimit(string? text, out TimeSpan? limit)
    {
        limit = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!text.Contains(':') || text.Trim().Split(':').Skip(1).Any(p => p.Length != 2) || !ClockOffsets.TryParseText(text, out var time)
            || time <= TimeSpan.Zero || time.Ticks % TimeSpan.TicksPerSecond != 0)
            return false;
        limit = time;
        return true;
    }

    /// <summary>True when <paramref name="legs"/> holds the leg from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static bool Contains(IReadOnlyList<NeutralLeg> legs, string from, string to) =>
        legs.Any(l => l.Is(from, to));

    /// <summary>
    /// The legs of a group's courses, each once, in the order first met: the legs of its own course order (numbered), or
    /// — when <paramref name="variants"/> are given (scatter, relay leg courses) — of every variant, tagged with the
    /// variants' codes and numbered only when all of them have it at the same place.
    /// </summary>
    public static IReadOnlyList<CourseLeg> GroupLegs(
        string? courseOrder, IReadOnlyList<(string Code, string CourseOrder)> variants, IReadOnlySet<string> startFinishCodes)
    {
        if (variants.Count == 0)
            return LegsOf(courseOrder, startFinishCodes);

        var legs = new List<CourseLeg>();
        foreach (var (code, order) in variants)
        {
            foreach (var leg in LegsOf(order, startFinishCodes))
            {
                var at = legs.FindIndex(l => new NeutralLeg(l.From, l.To).Is(leg.From, leg.To));
                if (at < 0)
                {
                    legs.Add(leg with { Variants = [code.Trim()] });
                    continue;
                }
                var known = legs[at];
                var same = known.FromNumber == leg.FromNumber && known.ToNumber == leg.ToNumber;
                legs[at] = known with
                {
                    FromNumber = same ? known.FromNumber : null,
                    ToNumber = same ? known.ToNumber : null,
                    Variants = known.Variants.Contains(code.Trim()) ? known.Variants : [.. known.Variants, code.Trim()]
                };
            }
        }
        return legs;
    }

    /// <summary>
    /// <paramref name="legs"/> as course legs, numbered by <paramref name="courseOrder"/> where it has the leg once (for
    /// the protocol line «3→4 (45→52)»); a leg the order lacks or repeats stays unnumbered.
    /// </summary>
    public static IReadOnlyList<CourseLeg> Numbered(
        IReadOnlyList<NeutralLeg> legs, string? courseOrder, IReadOnlySet<string> startFinishCodes)
    {
        var course = LegsOf(courseOrder, startFinishCodes);
        return legs.Select(leg =>
        {
            var found = course.Where(c => leg.Is(c.From, c.To)).ToList();
            return (found.Count == 1 ? found[0] : new CourseLeg(leg.From, leg.To, null, null, [])) with { Limit = leg.Limit };
        }).ToList();
    }

    /// <summary>
    /// A leg as text: «45→52», with the control numbers first when known — «3→4 (45→52)»; the start and the finish are
    /// <paramref name="startMark"/> / <paramref name="finishMark"/> («С→1 (С→31)»). A leg with a limit ends with it, worded by
    /// <paramref name="limitFormat"/> («3→4 (45→52) до 1:00»).
    /// </summary>
    public static string Describe(CourseLeg leg, string startMark, string finishMark, string limitFormat = "≤{0}") =>
        DescribeEnds(leg, startMark, finishMark)
        + (leg.Limit is { } limit ? " " + string.Format(limitFormat, ShownTime.Span(limit)) : string.Empty);

    private static string DescribeEnds(CourseLeg leg, string startMark, string finishMark)
    {
        var codes = $"{(leg.From.Length == 0 ? startMark : leg.From)}→{(leg.To.Length == 0 ? finishMark : leg.To)}";
        if (leg.FromNumber is not { } from || leg.ToNumber is not { } to)
            return codes;
        var numbers = $"{(leg.From.Length == 0 ? startMark : from.ToString(CultureInfo.InvariantCulture))}→"
            + $"{(leg.To.Length == 0 ? finishMark : to.ToString(CultureInfo.InvariantCulture))}";
        return $"{numbers} ({codes})";
    }

    /// <summary>
    /// Which rows of a passage lie inside a taken-off stretch and what was taken off each (null = the row is outside): the rows after the stretch's first control up to and including
    /// its last (the start row stands for the start, the finish row for the finish; off-course punches between them too). The
    /// stretch ends at the first on-course row of its last control with an on-course row of its first control before it, and
    /// starts at the nearest such row — so a course that visits a control twice marks the visit the leg runs from. Where a
    /// limit cut the deduction it is used up from the start of the stretch on.
    /// </summary>
    public static NeutralRow?[] PassageRows(IReadOnlyList<PassagePunch> passage, NeutralDeduction neutral)
    {
        var marks = new NeutralRow?[passage.Count];
        var rowTimes = RowTimes(passage);
        foreach (var leg in neutral.Legs)
        {
            for (var to = 0; to < passage.Count; to++)
            {
                if (!IsEnd(passage[to], leg.To, PassageKind.Finish))
                    continue;
                var from = to - 1;
                while (from >= 0 && !IsEnd(passage[from], leg.From, PassageKind.Start))
                    from--;
                if (from < 0)
                    continue;
                var left = leg.Whole is null ? TimeSpan.MaxValue : leg.Time;
                for (var i = from + 1; i <= to; i++)
                {
                    var taken = rowTimes[i] < left ? rowTimes[i] : left;
                    marks[i] = new NeutralRow(taken, rowTimes[i] - taken);
                    left -= taken;
                }
                break;
            }
        }
        return marks;
    }

    // Each row's time from the previous timed row (the start before the first); zero where it has none.
    private static TimeSpan[] RowTimes(IReadOnlyList<PassagePunch> passage)
    {
        var times = new TimeSpan[passage.Count];
        var previous = TimeSpan.Zero;
        for (var i = 0; i < passage.Count; i++)
        {
            if (passage[i].Elapsed is not { } elapsed)
                continue;
            times[i] = elapsed > previous ? elapsed - previous : TimeSpan.Zero;
            previous = elapsed;
        }
        return times;
    }

    /// <summary>
    /// Each passage row's time from the start without the time taken off before it (null where the row has none): a row in
    /// a taken-off stretch (<paramref name="neutralRows"/>, see <see cref="PassageRows"/>) adds what was taken off it, so the
    /// time stands still over the stretch (past its limit it runs on) and the finish reads the net result.
    /// </summary>
    public static TimeSpan?[] NetElapsed(IReadOnlyList<PassagePunch> passage, IReadOnlyList<NeutralRow?> neutralRows)
    {
        var net = new TimeSpan?[passage.Count];
        var taken = TimeSpan.Zero;
        for (var i = 0; i < passage.Count; i++)
        {
            if (passage[i].Elapsed is not { } elapsed)
                continue;
            if (i < neutralRows.Count && neutralRows[i] is { } row)
                taken += row.Taken;
            net[i] = elapsed - taken;
        }
        return net;
    }

    // A passage row standing for an end of a stretch: the start / finish row for an empty code, else an on-course punch of it.
    private static bool IsEnd(PassagePunch row, string code, PassageKind box) =>
        code.Length == 0
            ? row.Kind == box
            : row.Kind == PassageKind.Control && row.OnCourse
              && string.Equals(row.Code.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A taken-off stretch as text: «45→52», the start / finish as the marks; one its limit cut also says how —
    /// «45→52: 1:29 − 1:00».</summary>
    public static string Describe(NeutralLegTime leg, string startMark, string finishMark) =>
        $"{(leg.From.Length == 0 ? startMark : leg.From)}→{(leg.To.Length == 0 ? finishMark : leg.To)}"
        + (leg.Whole is { } whole ? $": {ShownTime.Span(whole)} − {ShownTime.Span(leg.Time)}" : string.Empty);

    /// <summary>
    /// The legs of a plain course order in course order — start → first control, control → control, last control →
    /// finish — with the controls' numbers; the order's own start/finish boxes (<paramref name="startFinishCodes"/>) are
    /// not controls. Empty for a blank order or a «mixed» pattern (its any-of blocks have no fixed legs).
    /// </summary>
    public static IReadOnlyList<CourseLeg> LegsOf(string? courseOrder, IReadOnlySet<string> startFinishCodes)
    {
        if (string.IsNullOrWhiteSpace(courseOrder) || CourseVariantData.IsPatternText(courseOrder))
            return [];
        // The same reading of the order as the judging (Services.Results.CourseCodes): separators other than blanks too.
        var codes = OrientPyx.BusinessLogic.Services.Results.CourseCodes.SplitCodes(courseOrder)
            .Select(c => c.Trim())
            .Where(c => c.Length > 0 && !startFinishCodes.Contains(c))
            .ToList();
        if (codes.Count == 0)
            return [];
        var legs = new List<CourseLeg>(codes.Count + 1);
        for (var i = 0; i <= codes.Count; i++)
            legs.Add(new CourseLeg(
                i == 0 ? string.Empty : codes[i - 1], i == codes.Count ? string.Empty : codes[i], i, i + 1, []));
        return legs;
    }
}
