using System.Globalization;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Iof;
using OrientPyx.BusinessLogic.Services.Results;

namespace OrientPyx.BusinessLogic.Services;

// IOF 3.0 CourseData of one day: the mirror of what IofXmlParser reads, so the file
// imports back into the same control points, courses, variants and number assignments.
public sealed partial class IofExportBuilder
{
    public IofCourseDataDocument BuildCourseData(IofCourseExportData data, string creator, DateTimeOffset createTime)
    {
        ArgumentNullException.ThrowIfNull(data);

        var points = data.Controls
            .Where(c => c.Code.Trim().Length > 0)
            .OrderBy(c => c.Order)
            .GroupBy(c => c.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        var byCode = points.ToDictionary(c => c.Code.Trim(), StringComparer.OrdinalIgnoreCase);
        var startFinish = CourseCodes.StartFinishCodesOf(points);
        var disabled = CourseCodes.DisabledCodesOf(points);
        var scale = points.Select(c => c.MapScale).FirstOrDefault(s => s is > 0);

        var courses = new List<IofCourseDataCourse>();
        var classes = new List<IofClassCourseAssignment>();
        var persons = new List<IofPersonCourseAssignment>();
        var teams = new List<IofTeamCourseAssignment>();
        var simplified = new List<string>();

        // A course from an order: the course's own start, its controls (a «mixed» pattern as IOF can say it), its finish,
        // with the leg lengths. Null when it has fewer than the two controls IOF needs. A second course of the same name
        // is the same course when it runs the same steps, else it gets a number.
        IofCourseDataCourse? AddCourse(string name, string? family, string order, decimal? km, int? climb = null)
        {
            var (steps, approximate) = Steps(order, points, byCode, startFinish, disabled, scale);
            if (steps.Count < 2)
                return null;
            var unique = name;
            for (var k = 2; courses.FirstOrDefault(c => TextKey.Same(c.Name, unique)) is { } same; k++)
            {
                if (same.Controls.SequenceEqual(steps, StepComparer.Instance) && same.Family == family)
                    return same;
                unique = $"{name} ({k.ToString(CultureInfo.InvariantCulture)})";
            }
            var legs = steps.Select(s => s.LegLengthMetres).ToList();
            int? length = km is > 0 ? (int)Math.Round(km.Value * 1000m, MidpointRounding.AwayFromZero)
                : legs.Any(l => l is > 0) ? legs.Sum(l => l ?? 0)
                : null;
            var course = new IofCourseDataCourse(unique, family, length, steps, climb);
            courses.Add(course);
            if (approximate)
                simplified.Add(unique);
            return course;
        }

        foreach (var group in data.Groups)
        {
            var name = group.Name.Trim();
            if (name.Length == 0)
                continue;
            if (!group.UsesVariants || group.Variants.Count == 0)
            {
                if (AddCourse(name, null, group.CourseOrder, group.DistanceKm, group.ClimbMeters) is { } own)
                    classes.Add(new IofClassCourseAssignment(name, own.Name, own.Family, []));
                continue;
            }

            // Named courses (scatter variants, relay leg courses): the name / family the course file gave, else
            // «група_код» in the family «група» — what the import reads back into the same group and code.
            var byVariant = new Dictionary<string, IofCourseDataCourse>(TextKey.Comparer);
            foreach (var variant in group.Variants.OrderBy(v => v.Order))
            {
                var code = variant.Code.Trim();
                var course = AddCourse(
                    Blank(variant.SourceCourseName) ?? $"{name}_{code}",
                    Blank(variant.SourceCourseFamily) ?? name,
                    variant.CourseOrder,
                    km: null);
                if (course is null)
                    continue;
                byVariant.TryAdd(code, course);
                if (group.CoursePerLeg && variant.Leg is { } leg)
                    classes.Add(new IofClassCourseAssignment(name, course.Name, course.Family, [leg]));
            }
            // One assignment per course, by name and family: RouteGadget reads a ClassCourseAssignment only with a
            // CourseName (a family alone stops its course import); MeOS gathers the class's courses from all of them.
            if (!group.CoursePerLeg)
                foreach (var course in byVariant.Values.Distinct())
                    classes.Add(new IofClassCourseAssignment(name, course.Name, course.Family, []));

            foreach (var number in group.Numbers.OrderBy(n => n.Number))
            {
                var legs = number.Legs
                    .OrderBy(l => l.Leg)
                    .Select(l => byVariant.TryGetValue(l.Code.Trim(), out var c) ? new IofLegCourse(l.Leg, c.Name, c.Family) : null)
                    .OfType<IofLegCourse>()
                    .ToList();
                if (legs.Count == 0)
                    continue;
                var bib = number.Number.ToString(CultureInfo.InvariantCulture);
                if (group.IsRelay)
                    teams.Add(new IofTeamCourseAssignment(bib, Blank(number.TeamName), name, legs));
                else
                    persons.Add(new IofPersonCourseAssignment(bib, name, legs[0].CourseName, legs[0].CourseFamily));
            }
        }

        // Every control point of the day, then a code a course names that the day does not define (as a bare control,
        // so every course control has its definition).
        var controls = points
            .Select(p => new IofCourseDataControl(
                p.Code.Trim(),
                p.Type switch { ControlPointType.Start => IofControlKind.Start, ControlPointType.Finish => IofControlKind.Finish, _ => IofControlKind.Control },
                p.Latitude is { } lat && p.Longitude is not null ? Math.Round(lat, 7) : null,
                p.Latitude is not null && p.Longitude is { } lng ? Math.Round(lng, 7) : null,
                p.MapX is { } x && p.MapY is { } y ? new IofMapPoint(x, y) : null))
            .ToList();
        var defined = new HashSet<string>(controls.Select(c => c.Code), StringComparer.OrdinalIgnoreCase);
        foreach (var code in courses.SelectMany(c => c.Controls).SelectMany(s => s.Codes))
            if (defined.Add(code))
                controls.Add(new IofCourseDataControl(code, IofControlKind.Control, null, null, null));

        IofMapInfo? map = null;
        if (scale is { } s)
        {
            var mapped = controls.Where(c => c.MapPosition is not null).Select(c => c.MapPosition!).ToList();
            map = mapped.Count == 0
                ? new IofMapInfo(s, new IofMapPoint(0, 0), new IofMapPoint(0, 0))
                : new IofMapInfo(s,
                    new IofMapPoint(mapped.Min(p => p.X), mapped.Max(p => p.Y)),
                    new IofMapPoint(mapped.Max(p => p.X), mapped.Min(p => p.Y)));
        }

        return new IofCourseDataDocument(
            new IofDocumentHeader(creator, IofClock.Truncate(createTime)),
            new IofEvent(data.EventName.Trim(), data.Race.Date, null, data.Organiser.Trim(), []),
            new IofRaceCourseData(
                data.DayCount > 1 ? data.Race.DayNumber : null,
                map, controls, courses, classes, persons, teams),
            simplified);
    }

    // The steps of a course order: its start (the course's own, else the day's first), its controls without the day's
    // start / finish and the disabled ones (as the judging reads them), its finish; each with the leg to it (map
    // millimetres × scale when both ends have them, else the coordinates). Approximate = a «mixed» pattern IOF can say
    // only as a run in random order.
    private (List<IofCourseControlStep> Steps, bool Approximate) Steps(
        string order, IReadOnlyList<ControlPoint> points, IReadOnlyDictionary<string, ControlPoint> byCode,
        IReadOnlySet<string> startFinish, IReadOnlySet<string> disabled, int? scale)
    {
        var ends = CourseEnds.Of(order, points);
        bool Keep(string code) => code.Length > 0 && !startFinish.Contains(code) && !disabled.Contains(code);

        var steps = new List<IofCourseControlStep>();
        if (ends.Start is { } start)
            steps.Add(new IofCourseControlStep(IofControlKind.Start, [start.Code.Trim()], null));
        var approximate = false;
        foreach (var node in ParsePattern(order ?? string.Empty))
            Flatten(node, Keep, steps, ref approximate);
        if (ends.Finish is { } finish)
            steps.Add(new IofCourseControlStep(IofControlKind.Finish, [finish.Code.Trim()], null));

        for (var i = 1; i < steps.Count; i++)
            steps[i] = steps[i] with { LegLengthMetres = LegMetres(steps[i - 1].Codes[0], steps[i].Codes[0], byCode, scale) };
        return (steps, approximate);
    }

    private int? LegMetres(string from, string to, IReadOnlyDictionary<string, ControlPoint> byCode, int? scale)
    {
        if (!byCode.TryGetValue(from, out var a) || !byCode.TryGetValue(to, out var b))
            return null;
        decimal? km = scale is { } s && a.MapX is not null && a.MapY is not null && b.MapX is not null && b.MapY is not null
            ? _distance.TotalKilometresFromMap([new MapPoint(a.MapX, a.MapY), new MapPoint(b.MapX, b.MapY)], s)
            : a.Latitude is not null && a.Longitude is not null && b.Latitude is not null && b.Longitude is not null
                ? _distance.TotalKilometres([new GeoPoint(a.Latitude, a.Longitude), new GeoPoint(b.Latitude, b.Longitude)])
                : null;
        return km is { } d ? (int)Math.Round(d * 1000m, MidpointRounding.AwayFromZero) : null;
    }

    // ---------------------------------------------------------------------------------------------- «mixed» patterns

    // The pattern language of CoursePattern: a control, «<…>» an ordered run, «[N: …]» any N of the items.
    private abstract record PatternNode;

    private sealed record PatternLeaf(string Code) : PatternNode;

    private sealed record PatternRun(IReadOnlyList<PatternNode> Items) : PatternNode;

    private sealed record PatternChoice(int Count, IReadOnlyList<PatternNode> Items) : PatternNode;

    private static List<PatternNode> ParsePattern(string text)
    {
        var items = new List<PatternNode>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c is '>' or ']')
            {
                i++;
                continue;
            }
            if (c is '<' or '[')
            {
                var end = MatchingClose(text, i, c, c == '<' ? '>' : ']');
                var inner = end < 0 ? text[(i + 1)..] : text[(i + 1)..end];
                i = end < 0 ? text.Length : end + 1;
                if (c == '<')
                {
                    items.Add(new PatternRun(ParsePattern(inner)));
                    continue;
                }
                var colon = inner.IndexOf(':');
                var choice = ParsePattern(colon < 0 ? inner : inner[(colon + 1)..]);
                var count = colon >= 0 && int.TryParse(inner[..colon].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                    ? n
                    : choice.Count;
                items.Add(new PatternChoice(Math.Clamp(count, 0, choice.Count), choice));
                continue;
            }
            var from = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('<' or '[' or '>' or ']'))
                i++;
            items.Add(new PatternLeaf(text[from..i]));
        }
        return items;
    }

    private static int MatchingClose(string text, int open, char openCh, char closeCh)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == openCh)
                depth++;
            else if (text[i] == closeCh && --depth == 0)
                return i;
        }
        return -1;
    }

    // «[1: 31 32]» → one step «punch one of them»; «[3: 41 42 43]» (all of plain controls) → a run in random order;
    // anything else IOF cannot say (a nested block, «any 2 of 3») → every control it names in random order, approximate.
    private static void Flatten(PatternNode node, Func<string, bool> keep, List<IofCourseControlStep> steps, ref bool approximate)
    {
        switch (node)
        {
            case PatternLeaf leaf:
                if (keep(leaf.Code.Trim()))
                    steps.Add(new IofCourseControlStep(IofControlKind.Control, [leaf.Code.Trim()], null));
                break;
            case PatternRun run:
                foreach (var item in run.Items)
                    Flatten(item, keep, steps, ref approximate);
                break;
            case PatternChoice choice:
                var plain = choice.Items.All(i => i is PatternLeaf);
                var codes = choice.Items.OfType<PatternLeaf>().Select(l => l.Code.Trim()).Where(keep).ToList();
                if (plain && choice.Count == 1)
                {
                    if (codes.Count > 0)
                        steps.Add(new IofCourseControlStep(IofControlKind.Control, codes, null));
                }
                else if (plain && choice.Count == choice.Items.Count)
                {
                    steps.AddRange(codes.Select(code => new IofCourseControlStep(IofControlKind.Control, [code], null, RandomOrder: true)));
                }
                else
                {
                    approximate = true;
                    var inner = new List<IofCourseControlStep>();
                    foreach (var item in choice.Items)
                        Flatten(item, keep, inner, ref approximate);
                    steps.AddRange(inner.Select(s => s with { RandomOrder = true }));
                }
                break;
        }
    }

    // Two steps are the same when they name the same controls the same way (the leg lengths follow from them).
    private sealed class StepComparer : IEqualityComparer<IofCourseControlStep>
    {
        public static readonly StepComparer Instance = new();

        public bool Equals(IofCourseControlStep? x, IofCourseControlStep? y) =>
            x is not null && y is not null && x.Kind == y.Kind && x.RandomOrder == y.RandomOrder
            && x.Codes.SequenceEqual(y.Codes, StringComparer.OrdinalIgnoreCase);

        public int GetHashCode(IofCourseControlStep obj) => obj.Codes.Count;
    }
}
