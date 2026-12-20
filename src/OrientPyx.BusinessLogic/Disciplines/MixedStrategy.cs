using OrientPyx.Plugins.Sdk.Toolkit.Patterns;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Disciplines;

/// <summary>
/// Mixed course (змішаний): the course order is a <b>pattern</b> that mixes a prescribed order with
/// free-choice sections — an ordered run <c>&lt;41 42&gt;</c>, an "any N of" block <c>[2 45 46 47]</c>,
/// and nesting (see <see cref="CoursePattern"/>). It is judged like a set course but against
/// the pattern: every required control must be present in a valid order, extra/foreign punches ignored.
/// The control count is the number of punches the pattern requires; the splits render the actual passage
/// against the prescribed pattern, each punch flagged on/off course by whether the pattern consumed it.
/// </summary>
public sealed class MixedStrategy : DisciplineStrategyBase
{
    private readonly ICourseDistanceCalculator _distance;

    public MixedStrategy(ICourseDistanceCalculator distance) => _distance = distance;

    public override DisciplineId Id => DisciplineId.Mixed;

    /// <summary>The course order is a pattern — the groups page previews and validates it.</summary>
    public override bool UsesCoursePattern => true;

    /// <summary>Judged against a prescribed pattern — the draw warns on a shared opening control.</summary>
    public override bool ChecksStartControlClash => true;

    public override bool UsesColumn(GroupColumn column) => column switch
    {
        GroupColumn.CourseOrder => true,           // the order pattern
        _ => base.UsesColumn(column)
    };

    /// <summary>The control count is what the pattern actually requires — every control in an ordered
    /// section, plus N for each <c>[N …]</c> block — not the raw token count.</summary>
    public override int ControlCount(string courseOrder) => CoursePattern.Parse(courseOrder).RequiredCount;

    /// <summary>
    /// Same priority as a set course — DNF &gt; MP &gt; OVT &gt; OK:
    /// <list type="number">
    ///   <item>no finish punch ⇒ <see cref="FinishStatus.Dnf"/>;</item>
    ///   <item>the pattern is not satisfied by the punches (in a valid order) ⇒ <see cref="FinishStatus.Mp"/>
    ///   with the first control it could not place as the detail;</item>
    ///   <item>a time limit is set and (finish − start) exceeds it ⇒ <see cref="FinishStatus.Ovt"/>;</item>
    ///   <item>otherwise <see cref="FinishStatus.Ok"/>.</item>
    /// </list>
    /// Disabled («проблемні») controls are treated as satisfied wherever the pattern requires them.
    /// </summary>
    public override FinishStatusResult EvaluateFinish(FinishContext context)
    {
        if (context.FinishTime is null)
            return FinishStatusResult.Of(FinishStatus.Dnf);

        var pattern = CoursePattern.Parse(context.CourseOrderText);
        var ignored = IgnoredCodes(context.ExpectedControls, pattern);
        var match = CourseMatcher.MatchPattern(pattern, context.PunchedControls, ignored);
        if (!match.Ok)
        {
            // The greedy match said MP but the maximum match is complete: a greedy-walk weakness, kept as is
            // (the status must not change here) but logged so it can be fixed separately.
            if (match.Missed.Count == 0)
                System.Diagnostics.Debug.WriteLine(
                    $"[Mixed] greedy MP but full maximum match: '{context.CourseOrderText}' / '{string.Join(' ', context.PunchedControls)}'");
            return new FinishStatusResult(FinishStatus.Mp, match.FirstMissing ?? string.Empty) { Missed = match.Missed };
        }

        if (context.TimeLimit is { } limit && context.StartTime is { } start
            && context.FinishTime.Value - start > limit)
            return FinishStatusResult.Of(FinishStatus.Ovt);

        return FinishStatusResult.Of(FinishStatus.Ok);
    }

    /// <summary>
    /// A plain order is its own codes; a pattern resolves to the options this run took — the concrete order its splits
    /// list — with the disabled controls (and the order's start/finish boxes) in place.
    /// </summary>
    public override IReadOnlyList<string>? JudgedCourse(FinishContext context)
    {
        if (!CourseVariantData.IsPatternText(context.CourseOrderText))
            return PlainCourse(context);
        var pattern = CoursePattern.Parse(context.CourseOrderText);
        pattern.Match(context.PunchedControls, IgnoredCodes(context.ExpectedControls, pattern), out _, out _, out var resolved);
        return resolved.Select(c => c.Code).ToList();
    }

    /// <summary>
    /// Ordered (set-course-style) splits driven by the pattern. The <b>passage</b> keeps every punch in chip
    /// order; a punch is flagged <see cref="PassagePunch.OnCourse"/> when the pattern consumed it (a required
    /// control taken where the order allows). Every row carries a <b>display</b> leg/distance/pace measured
    /// from the preceding punch, so the read-out panel and the slip always show час перегону/довжина/швидкість.
    /// The <b>expected</b> list is the pattern's controls, each flagged taken/missing. Because a free-choice
    /// block has no single "next" control, this layout does not compute per-leg course splits (only the
    /// row-to-row display legs) — the ordering is judged, the leg times are shown against the actual passage.
    /// A plain order (no block) is laid out like a set course instead (<see cref="DisciplineStrategyBase.BuildOrderedSplits"/>).
    /// </summary>
    public override SplitsView BuildSplits(SplitsContext context)
    {
        var disabled = new HashSet<string>(
            context.DisabledControls.Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
        // The order's own start/finish boxes («С1 38 … Ф1», whatever they are called) become the pattern's markers:
        // not controls, and the «правильний порядок» line reads «С1 38 … Ф1» instead of «S С1 38 … Ф1 F».
        var (startBox, finishBox) = EdgeBoxes(context.CourseOrderText, context.ExpectedControls, disabled);
        var pattern = CoursePattern.Parse(context.CourseOrderText, startBox, finishBox);
        // Satisfied without a punch, exactly as EvaluateFinish judges them: the day's disabled controls, and every
        // other pattern code the caller left out of ExpectedControls — a start/finish box written into the order.
        // Their punches are dropped before matching, so requiring them broke the run at the very first item and the
        // splits showed every control off-course on an OK result.
        var ignored = IgnoredCodes(context.ExpectedControls, pattern);
        ignored.UnionWith(disabled);

        // A plain order (no <…>/[N: …] block — a relay leg's usual course) has one prescribed order, so its splits are
        // built exactly like a set course's: the optimal alignment, where a missed КП marks only itself (the greedy
        // walk below off-courses every later control after the first miss), plus the course legs. Against what the
        // pattern requires, as EvaluateFinish judges it.
        if (!CourseVariantData.IsPatternText(context.CourseOrderText))
        {
            var required = pattern.ControlCodes.Where(c => !ignored.Contains(c)).ToList();
            return BuildOrderedSplits(context, required, _distance) with { PrescribedPattern = pattern.NormalizedOrder() };
        }

        // Punch codes (trimmed, non-empty) in chip order, mapped back to their original punch for times/coords.
        var punches = context.Punches.Where(p => p.ControlCode.Trim().Length > 0).ToList();
        var codes = punches.Select(p => p.ControlCode.Trim()).ToList();
        pattern.Match(codes, ignored, out var onCourse, out _, out var resolved);

        DateTimeOffset? prevAny = context.StartTime;
        var prevAnyPoint = context.StartCoord;
        var prevAnyMap = context.StartMap;

        var passage = new List<PassagePunch>(punches.Count + 2)
        {
            // Start marker (reference point — no leg/elapsed).
            new(0, string.Empty, OnCourse: false, context.StartTime, Leg: null, Elapsed: TimeSpan.Zero, PassageKind.Start)
        };

        var index = 0;
        for (var i = 0; i < punches.Count; i++)
        {
            var punch = punches[i];
            var code = codes[i];
            var elapsed = context.StartTime is { } s && punch.Time is { } t ? t - s : (TimeSpan?)null;

            var toPoint = ResolveCoord(context, code);
            var toMap = ResolveMap(context, code);
            var displayLeg = prevAny is { } pa && punch.Time is { } dt ? dt - pa : (TimeSpan?)null;
            var displayKm = LegDistanceKm(_distance, context, prevAnyPoint, toPoint, prevAnyMap, toMap);
            var displayPace = PaceSecondsPerKm(displayLeg, displayKm);

            passage.Add(new PassagePunch(++index, code, onCourse[i], punch.Time, Leg: null, elapsed,
                PassageKind.Control, LegKm: null, PaceSecondsPerKm: null,
                DisplayLeg: displayLeg, DisplayLegKm: displayKm, DisplayPace: displayPace));

            if (punch.Time is not null)
                prevAny = punch.Time;
            if (toPoint.HasCoordinates)
                prevAnyPoint = toPoint;
            if (toMap.HasCoordinates)
                prevAnyMap = toMap;
        }

        // Finish marker (elapsed = finish − start; display leg from the last punch to the finish).
        var finishElapsed = context.StartTime is { } fs && context.FinishTime is { } ft ? ft - fs : (TimeSpan?)null;
        var finishDisplayLeg = prevAny is { } fdp && context.FinishTime is { } fdt ? fdt - fdp : (TimeSpan?)null;
        var finishDisplayKm = LegDistanceKm(_distance, context, prevAnyPoint, context.FinishCoord, prevAnyMap, context.FinishMap);
        var finishDisplayPace = PaceSecondsPerKm(finishDisplayLeg, finishDisplayKm);
        passage.Add(new PassagePunch(0, string.Empty, OnCourse: false,
            context.FinishTime, Leg: null, finishElapsed, PassageKind.Finish, LegKm: null, PaceSecondsPerKm: null,
            DisplayLeg: finishDisplayLeg, DisplayLegKm: finishDisplayKm, DisplayPace: finishDisplayPace));

        // Expected = the run resolved to ONE concrete order. A pattern with free-choice blocks allows many
        // valid orders, so listing every alternative (the pattern's whole code list) would show controls the
        // runner never had to take and number them meaninglessly. Instead the match collapses each block to
        // the options this runner actually took — and, past where the run broke down, to the block's leading
        // options — giving the variant they were on, in order, each flagged taken or missing.
        var expected = new List<ExpectedControl>(resolved.Count);
        var seq = 0;
        foreach (var control in resolved)
        {
            var isIgnored = ignored.Contains(control.Code);
            // A start/finish box written into the order is not a control: no row, not counted («взято 18 з 18»).
            if (isIgnored && !disabled.Contains(control.Code))
                continue;
            expected.Add(new ExpectedControl(
                isIgnored ? 0 : ++seq, control.Code, Taken: control.Taken, Ignored: isIgnored));
        }

        return new SplitsView
        {
            Layout = SplitsLayout.Ordered,
            Passage = passage,
            Expected = expected,
            PrescribedPattern = pattern.NormalizedOrder(),
            DisabledControls = context.DisabledControls,
            // Counted over the resolved variant, not the consumed punches: the passage can carry more
            // on-course marks than the course has positions (a block re-offering options, a repeat), which
            // is what made the summary read an impossible "взято 15 з 5".
            VisitedCount = expected.Count(c => c.Taken),
            ExpectedCount = expected.Count
        };
    }

    // The first / last bare token of the order when it is a start / finish box: a code the caller left out of
    // ExpectedControls (which drops the day's start/finish control-point types) that is not a disabled control. Told by
    // type, so any name works («С1», «Ста1», «K1»). None when the caller gave no controls to compare against.
    private static (string? Start, string? Finish) EdgeBoxes(
        string courseOrder, IReadOnlyList<string> expectedControls, IReadOnlySet<string> disabled)
    {
        var tokens = courseOrder.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || expectedControls.Count == 0)
            return (null, null);

        var controls = new HashSet<string>(expectedControls.Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
        bool IsBox(string token) =>
            token.IndexOfAny(['<', '>', '[', ']', ':']) < 0 && !controls.Contains(token) && !disabled.Contains(token);

        var start = IsBox(tokens[0]) ? tokens[0] : null;
        var finish = tokens.Length > 1 && IsBox(tokens[^1]) ? tokens[^1] : null;
        return (start, finish);
    }

    // The pattern's controls that the caller dropped from ExpectedControls (the flattened allowed list) —
    // i.e. the day's disabled («проблемні») controls and start/finish codes that appear in this course. Comparing
    // the pattern's codes against the flattened list recovers them without the strategy needing the day's sets.
    private static HashSet<string> IgnoredCodes(
        IReadOnlyList<string> expectedControls, CoursePattern pattern)
    {
        var kept = new HashSet<string>(expectedControls.Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in pattern.ControlCodes)
            if (!kept.Contains(code))
                ignored.Add(code);
        return ignored;
    }
}
