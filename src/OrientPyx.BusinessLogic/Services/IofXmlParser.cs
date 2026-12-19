using System.Globalization;
using System.Xml.Linq;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Default <see cref="IIofXmlParser"/>. Reads both IOF data-standard 2.0.3 and 3.0 CourseData
/// documents into <see cref="IofCourseData"/>.
///
/// The two standards differ in shape, so element names are matched by local name (ignoring the
/// XML namespace that 3.0 declares and 2.0.3 omits):
/// <list type="bullet">
///   <item>2.0.3 — controls in &lt;Control&gt;/&lt;StartPoint&gt;/&lt;FinishPoint&gt; with a
///   &lt;ControlCode&gt; child; geographic position (when present) is a projected
///   &lt;ControlPosition&gt; in EPSG:3857 metres, converted to WGS-84 here.</item>
///   <item>3.0 — controls in &lt;Control&gt; with an &lt;Id&gt; child and a &lt;Position&gt;
///   carrying WGS-84 lng/lat attributes directly.</item>
/// </list>
/// </summary>
public sealed class IofXmlParser : IIofXmlParser
{
    public IofCourseData Parse(string xml) => Parse(xml, raceNumber: null);

    public IofCourseData Parse(string xml, int? raceNumber)
    {
        if (string.IsNullOrWhiteSpace(xml))
            throw new IofXmlFormatException("The file is empty.");

        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (Exception ex)
        {
            throw new IofXmlFormatException("The file is not valid XML: " + ex.Message);
        }

        var root = doc.Root;
        if (root is null || !LocalNameIs(root, "CourseData"))
            throw new IofXmlFormatException("The file is not an IOF CourseData document.");

        var version = DetectVersion(root);
        var isV3 = version.StartsWith("3.", StringComparison.Ordinal);

        // 3.0 wraps the data in <RaceCourseData> — one per race of a multi-race event (its @raceNumber, else its
        // position); the race asked for is read, else the first one (flagged unresolved when there were several).
        // 2.0.3 keeps everything directly under the root.
        var races = isV3
            ? root.Elements().Where(e => LocalNameIs(e, "RaceCourseData")).ToList()
            : [];
        var raceNumbers = races
            .Select((r, i) => ParseInt(r.Attribute("raceNumber")?.Value) is { } n && n > 0 ? n : i + 1)
            .ToList();
        var raceIndex = raceNumber is { } wanted ? raceNumbers.IndexOf(wanted) : -1;
        var data = !isV3 ? root
            : races.Count == 0 ? root
            : races[Math.Max(0, raceIndex)];

        var controls = isV3 ? ReadControlsV3(data) : ReadControlsV2(data);

        // Start/finish codes, so scatter de-duplication compares only the running order (two variants that
        // differ solely by whether they list the finish box are the same order, not distinct petals).
        var startFinishCodes = new HashSet<string>(
            controls
                .Where(c => c.Type is ControlPointType.Start or ControlPointType.Finish)
                .Select(c => c.Code),
            StringComparer.OrdinalIgnoreCase);

        var multiRace = races.Count > 1;
        return new IofCourseData
        {
            Version = version,
            MapScale = ReadScale(data),
            Controls = controls,
            Courses = isV3 ? ReadCoursesV3(data, startFinishCodes) : ReadCoursesV2(data, startFinishCodes),
            RaceNumbers = multiRace ? raceNumbers : [],
            RaceNumber = multiRace ? raceNumbers[Math.Max(0, raceIndex)] : null,
            RaceUnresolved = multiRace && raceIndex < 0
        };
    }

    // --- Version detection

    private static string DetectVersion(XElement root)
    {
        // 3.0 carries the version as an attribute on the root.
        var attr = root.Attribute("iofVersion")?.Value;
        if (!string.IsNullOrWhiteSpace(attr))
            return attr.Trim();

        // 2.0.3 carries it as a child element: <IOFVersion version="2.0.3" />.
        var versionElement = Child(root, "IOFVersion");
        var elementVersion = versionElement?.Attribute("version")?.Value;
        if (!string.IsNullOrWhiteSpace(elementVersion))
            return elementVersion.Trim();

        // No explicit marker: infer from shape. A <RaceCourseData> child means 3.0.
        return Child(root, "RaceCourseData") is not null ? "3.0" : "2.0.3";
    }

    // --- 2.0.3

    private static IReadOnlyList<IofControl> ReadControlsV2(XElement data)
    {
        var controls = new List<IofControl>();

        foreach (var element in data.Elements())
        {
            var type = LocalName(element) switch
            {
                "StartPoint" => (ControlPointType?)ControlPointType.Start,
                "FinishPoint" => ControlPointType.Finish,
                "Control" => ControlPointType.Regular,
                _ => null
            };
            if (type is null)
                continue;

            var code = Trim(ChildValue(element, "ControlCode")
                            ?? ChildValue(element, "StartPointCode")
                            ?? ChildValue(element, "FinishPointCode"));
            if (string.IsNullOrEmpty(code))
                continue;

            var (lat, lon) = ReadProjectedPosition(element);
            var (mapX, mapY) = ReadMapPosition(element);
            controls.Add(new IofControl
            {
                Code = code,
                Type = type.Value,
                Latitude = lat,
                Longitude = lon,
                MapX = mapX,
                MapY = mapY
            });
        }

        return controls;
    }

    private static IReadOnlyList<IofCourse> ReadCoursesV2(XElement data, IReadOnlySet<string> startFinishCodes)
    {
        var courses = new List<IofCourse>();
        var combinations = ReadTeamCombinationsV2(data);

        foreach (var course in data.Elements().Where(e => LocalNameIs(e, "Course")))
        {
            var name = Trim(ChildValue(course, "CourseName"));

            // 2.0.3 nests each running order inside a <CourseVariation>; a scatter or relay course carries several
            // (with an optional <Name> per variation). Read them all and fall back to the course itself when there
            // is no <CourseVariation> at all.
            var variations = course.Elements().Where(e => LocalNameIs(e, "CourseVariation")).ToList();
            var sources = variations.Count > 0 ? variations : [course];

            var raw = new List<ParsedVariation>();
            foreach (var variation in sources)
            {
                var codes = new List<string>();
                AddCode(codes, Trim(ChildValue(variation, "StartPointCode")));
                foreach (var cc in variation.Elements().Where(e => LocalNameIs(e, "CourseControl")))
                    AddCode(codes, Trim(ChildValue(cc, "ControlCode")));
                AddCode(codes, Trim(ChildValue(variation, "FinishPointCode")));

                var variationName = Trim(ChildValue(variation, "Name"));
                raw.Add(new ParsedVariation(
                    variationName,
                    Trim(ChildValue(variation, "CourseVariationId")),
                    codes,
                    ParseMetres(ChildValue(variation, "CourseLength")),
                    ParseMetres(ChildValue(variation, "CourseClimb")),
                    SourceName: variationName.Length > 0 ? variationName : null,
                    SourceFamily: name.Length > 0 ? name : null));
            }

            var courseId = Trim(ChildValue(course, "CourseId"));
            var picks = courseId.Length > 0 && combinations.TryGetValue(courseId, out var list) ? list : [];
            // The classes that run the course: its <ClassShortName>s (MeOS reads them the same way).
            var classes = course.Elements()
                .Where(e => LocalNameIs(e, "ClassShortName"))
                .Select(e => Trim(e.Value))
                .Where(c => c.Length > 0)
                .Distinct(TextKey.Comparer)
                .ToList();
            courses.Add(BuildCourse(name, raw, startFinishCodes, picks, classes));
        }

        return courses;
    }

    /// <summary>
    /// OCAD's 2.0.3 relay export lists, after the courses, one &lt;TeamCombination&gt; per team: its &lt;StartNo&gt;,
    /// the &lt;CourseId&gt; and per &lt;Leg&gt; the &lt;LegNo&gt; with the &lt;CourseVariationId&gt; (and &lt;Name&gt;) of
    /// the variation that leg runs. Grouped by course id; entries without a number or a leg are skipped.
    /// </summary>
    private static Dictionary<string, List<VariationPick>> ReadTeamCombinationsV2(XElement data)
    {
        var result = new Dictionary<string, List<VariationPick>>(StringComparer.Ordinal);
        foreach (var combination in data.Elements().Where(e => LocalNameIs(e, "TeamCombination")))
        {
            var number = LeadingNumber(ChildValue(combination, "StartNo"));
            var courseId = Trim(ChildValue(combination, "CourseId"));
            if (number is null || courseId.Length == 0)
                continue;
            foreach (var leg in combination.Elements().Where(e => LocalNameIs(e, "Leg")))
            {
                if (ParseInt(ChildValue(leg, "LegNo")) is not { } legNo || legNo < 1)
                    continue;
                if (!result.TryGetValue(courseId, out var list))
                    result[courseId] = list = [];
                list.Add(new VariationPick(number.Value, legNo,
                    Trim(ChildValue(leg, "CourseVariationId")), Trim(ChildValue(leg, "Name"))));
            }
        }
        return result;
    }

    /// <summary>
    /// Reads a 2.0.3 &lt;ControlPosition&gt; (EPSG:3857 metres) and converts it to WGS-84.
    /// Returns (null, null) when the element has no projected position — older exports carry only
    /// &lt;MapPosition&gt;, which is paper millimetres and not geographic, so it is intentionally
    /// ignored here.
    /// </summary>
    private static (double? lat, double? lon) ReadProjectedPosition(XElement element)
    {
        var position = Child(element, "ControlPosition");
        if (position is null)
            return (null, null);

        var x = ParseDouble(position.Attribute("x")?.Value);
        var y = ParseDouble(position.Attribute("y")?.Value);
        if (x is null || y is null)
            return (null, null);

        return WebMercatorToWgs84(x.Value, y.Value);
    }

    /// <summary>
    /// Reads a <c>&lt;MapPosition&gt;</c> (paper millimetres on the printed map), shared by both
    /// standards. Returns (null, null) when absent. Combined with the map scale this gives the
    /// course distance orienteering software prints, undistorted by any geographic projection — and
    /// it is the only positional data some exports (e.g. Condes 3.0) carry at all.
    /// </summary>
    private static (double? x, double? y) ReadMapPosition(XElement element)
    {
        var position = Child(element, "MapPosition");
        if (position is null)
            return (null, null);

        return (ParseDouble(position.Attribute("x")?.Value), ParseDouble(position.Attribute("y")?.Value));
    }

    // --- 3.0

    private static IReadOnlyList<IofControl> ReadControlsV3(XElement data)
    {
        // OCAD's 3.0 export gives each <Control> definition only an <Id>, no `type` attribute, so
        // start/finish are not marked there. The kind is instead carried by each <CourseControl
        // type="Start|Finish|Control"> usage inside the courses. Build a code→type map from those
        // first and fall back to the (usually absent) `type` attribute on the definition.
        var typesFromCourses = ReadControlTypesFromCoursesV3(data);
        var nonPunching = ReadNonPunchingCodesV3(data);
        var scores = ReadScoresV3(data);
        var controls = new List<IofControl>();

        foreach (var element in data.Elements().Where(e => LocalNameIs(e, "Control")))
        {
            var code = Trim(ChildValue(element, "Id"));
            if (string.IsNullOrEmpty(code) || nonPunching.Contains(code))
                continue; // a crossing point / end of marked route has no station: not a control point

            var position = Child(element, "Position");
            var lat = ParseDouble(position?.Attribute("lat")?.Value);
            var lon = ParseDouble(position?.Attribute("lng")?.Value);
            var (mapX, mapY) = ReadMapPosition(element);

            var type = typesFromCourses.TryGetValue(code, out var courseType)
                ? courseType
                : MapV3Type(element.Attribute("type")?.Value);

            controls.Add(new IofControl
            {
                Code = code,
                Type = type,
                Latitude = lat,
                Longitude = lon,
                MapX = mapX,
                MapY = mapY,
                Score = scores.TryGetValue(code, out var score) ? score : null
            });
        }

        return controls;
    }

    // The score of each control in a score / rogaine course (<CourseControl><Score>): the first positive one per code.
    private static Dictionary<string, int> ReadScoresV3(XElement data)
    {
        var scores = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var course in data.Elements().Where(e => LocalNameIs(e, "Course")))
        foreach (var cc in course.Elements().Where(e => LocalNameIs(e, "CourseControl")))
        {
            if (ParseDouble(ChildValue(cc, "Score")) is not { } score || score <= 0 || score > int.MaxValue)
                continue;
            foreach (var code in ControlAlternatives(cc))
                scores.TryAdd(code, (int)Math.Round(score, MidpointRounding.AwayFromZero));
        }
        return scores;
    }

    /// <summary>
    /// Scans every 3.0 &lt;Course&gt;/&lt;CourseControl type="..."&gt; and maps each control code to
    /// its kind. A Start/Finish marking wins over Control, so a code used both as a course start and
    /// (theoretically) a regular control is still reported as a start.
    /// </summary>
    private static Dictionary<string, ControlPointType> ReadControlTypesFromCoursesV3(XElement data)
    {
        var types = new Dictionary<string, ControlPointType>(StringComparer.Ordinal);

        foreach (var course in data.Elements().Where(e => LocalNameIs(e, "Course")))
        foreach (var cc in course.Elements().Where(e => LocalNameIs(e, "CourseControl")))
        {
            var code = Trim(ChildValue(cc, "Control"));
            if (string.IsNullOrEmpty(code))
                continue;

            var type = MapV3Type(cc.Attribute("type")?.Value);
            if (types.TryGetValue(code, out var existing) && existing != ControlPointType.Regular)
                continue; // keep a previously seen Start/Finish marking

            types[code] = type;
        }

        return types;
    }

    /// <summary>
    /// The codes a 3.0 file uses only as a crossing point or the end of a marked route (<c>type="CrossingPoint"</c> /
    /// <c>"EndOfMarkedRoute"</c>): no station stands there, so they are no control point and no part of a running
    /// order (else every runner would be MP on them). A <c>&lt;CourseControl&gt;</c>'s own type wins over its
    /// control's; a code also used as an ordinary control anywhere is kept.
    /// </summary>
    private static HashSet<string> ReadNonPunchingCodesV3(XElement data)
    {
        var definedTypes = DefinedControlTypesV3(data);
        var crossing = new HashSet<string>(StringComparer.Ordinal);
        var punched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var course in data.Elements().Where(e => LocalNameIs(e, "Course")))
        foreach (var cc in course.Elements().Where(e => LocalNameIs(e, "CourseControl")))
        {
            foreach (var code in ControlAlternatives(cc))
                (IsNonPunching(EffectiveTypeV3(cc, code, definedTypes)) ? crossing : punched).Add(code);
        }
        foreach (var (code, type) in definedTypes)
            if (IsNonPunching(type))
                crossing.Add(code);
        crossing.ExceptWith(punched);
        return crossing;
    }

    // The `type` written on each 3.0 <Control> definition, by code.
    private static Dictionary<string, string> DefinedControlTypesV3(XElement data)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in data.Elements().Where(e => LocalNameIs(e, "Control")))
        {
            var code = Trim(ChildValue(element, "Id"));
            var type = element.Attribute("type")?.Value;
            if (code.Length > 0 && !string.IsNullOrWhiteSpace(type))
                types.TryAdd(code, type.Trim());
        }
        return types;
    }

    // A <CourseControl>'s type: its own attribute, else the type of the control it names, else an ordinary control.
    private static string EffectiveTypeV3(XElement courseControl, string code, IReadOnlyDictionary<string, string> definedTypes) =>
        courseControl.Attribute("type")?.Value?.Trim() is { Length: > 0 } own ? own
        : definedTypes.TryGetValue(code, out var defined) ? defined
        : "Control";

    private static bool IsNonPunching(string? type) => type is "CrossingPoint" or "EndOfMarkedRoute";

    // The codes a <CourseControl> lists — usually one; several mean «punch one of them».
    private static List<string> ControlAlternatives(XElement courseControl) =>
        courseControl.Elements()
            .Where(e => LocalNameIs(e, "Control"))
            .Select(e => Trim(e.Value))
            .Where(c => c.Length > 0)
            .ToList();

    /// <summary>
    /// Reads one 3.0 course's running order: the codes (the first alternative of each <c>&lt;CourseControl&gt;</c>,
    /// crossing points left out) and — when the course gives a choice — the «mixed» pattern of it (C4 / C5): a control
    /// with several alternatives becomes <c>[1: 31 32]</c>, a run of controls marked <c>randomOrder="true"</c>
    /// becomes <c>[N: …]</c> over all of them. Start and finish stay out of the pattern (the day's control types
    /// define them). Null pattern for a plain ordered course.
    /// </summary>
    private static (List<string> Codes, string? Pattern) ReadRunningOrderV3(
        XElement course, IReadOnlyDictionary<string, string> definedTypes)
    {
        var codes = new List<string>();
        var tokens = new List<string>();
        var randomRun = new List<string>();
        var hasChoice = false;

        void FlushRandom()
        {
            if (randomRun.Count > 1)
            {
                tokens.Add($"[{randomRun.Count.ToString(CultureInfo.InvariantCulture)}: {string.Join(' ', randomRun)}]");
                hasChoice = true;
            }
            else if (randomRun.Count == 1)
                tokens.Add(randomRun[0]);
            randomRun.Clear();
        }

        foreach (var cc in course.Elements().Where(e => LocalNameIs(e, "CourseControl")))
        {
            var alternatives = ControlAlternatives(cc);
            if (alternatives.Count == 0)
                continue;
            var type = EffectiveTypeV3(cc, alternatives[0], definedTypes);
            if (IsNonPunching(type))
                continue;

            AddCode(codes, alternatives[0]);
            if (type is "Start" or "Finish")
            {
                FlushRandom();
                continue;
            }

            var item = alternatives.Count > 1 ? $"[1: {string.Join(' ', alternatives)}]" : alternatives[0];
            hasChoice |= alternatives.Count > 1;
            if (cc.Attribute("randomOrder")?.Value?.Trim() is "true" or "1")
                randomRun.Add(item);
            else
            {
                FlushRandom();
                tokens.Add(item);
            }
        }
        FlushRandom();

        return (codes, hasChoice ? string.Join(' ', tokens) : null);
    }

    private static IReadOnlyList<IofCourse> ReadCoursesV3(XElement data, IReadOnlySet<string> startFinishCodes)
    {
        var definedTypes = DefinedControlTypesV3(data);

        // Every <Course> once, in file order.
        var items = new List<CourseItem>();
        foreach (var course in data.Elements().Where(e => LocalNameIs(e, "Course")))
        {
            var (codes, pattern) = ReadRunningOrderV3(course, definedTypes);
            items.Add(new CourseItem(
                Trim(ChildValue(course, "Name")), Trim(ChildValue(course, "CourseFamily")), codes,
                ParseMetres(ChildValue(course, "Length")), ParseMetres(ChildValue(course, "Climb")), pattern));
        }

        // What the import makes one course of: first the classes' (<ClassCourseAssignment> — the classes running the same
        // courses on the same legs share one), then the courses no class names, grouped by <CourseFamily> so a scatter
        // family's variants stay together (a course with no family is its own). The family name (not the per-variant
        // "…_A" name) is such a unit's name, so it matches the participants' group, while each variant keeps its own
        // suffix as its code. Units in the order of their first course in the file.
        var units = ClassUnitsV3(data, items);
        var assigned = units.SelectMany(u => u.Entries).Select(e => e.Item).ToHashSet();
        var byFamily = new Dictionary<string, CourseUnit>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            if (assigned.Contains(i))
                continue;
            var family = items[i].Family;
            if (family.Length > 0 && byFamily.TryGetValue(family, out var unit))
            {
                unit.Entries.Add(new UnitEntry(i, null));
                continue;
            }
            unit = new CourseUnit(family.Length > 0 ? family : items[i].Name, [], [new UnitEntry(i, null)]);
            if (family.Length > 0)
                byFamily[family] = unit;
            units.Add(unit);
        }

        // The relay / per-runner assignments, each to every unit holding the course it names (in the family it names).
        var picks = ReadCourseAssignmentsV3(data).ToList();

        var courses = new List<IofCourse>();
        foreach (var unit in units.OrderBy(u => u.Entries.Min(e => e.Item)))
        {
            var unitItems = unit.Entries.Select(e => items[e.Item]).ToList();
            // A variant's code is its course-name suffix past the family name ("…_розсіювання_A" → "A"), else past the
            // unit's name; BuildCourse falls back to A/B/… by order when it is blank or taken. The full course name is the
            // key the assignments refer to it by — and, with its family, kept for the IOF export.
            var families = unitItems.Select(c => c.Family).Distinct(StringComparer.Ordinal).ToList();
            var codeBase = families.Count == 1 && families[0].Length > 0 ? families[0] : unit.Name;
            var raw = unit.Entries
                .Select(e =>
                {
                    var item = items[e.Item];
                    return new ParsedVariation(
                        VariantSuffix(item.Name, codeBase), item.Name, item.Codes, item.Length, item.Climb,
                        Pattern: item.Pattern,
                        SourceName: item.Name.Length > 0 ? item.Name : null,
                        SourceFamily: item.Family.Length > 0 ? item.Family : null,
                        Leg: e.Leg);
                })
                .ToList();
            var unitPicks = picks
                .Where(p => unitItems.Any(c => string.Equals(c.Name, p.CourseName, StringComparison.OrdinalIgnoreCase)
                                               && (p.Family.Length == 0 || string.Equals(c.Family, p.Family, StringComparison.Ordinal))))
                .Select(p => p.Pick)
                .ToList();
            courses.Add(BuildCourse(unit.Name, raw, startFinishCodes, unitPicks, unit.Classes));
        }

        return courses;
    }

    // One 3.0 <Course> read from the file: its name, family, running order (with its «mixed» pattern) and length / climb.
    private sealed record CourseItem(
        string Name, string Family, IReadOnlyList<string> Codes, int? Length, int? Climb, string? Pattern);

    // What the import makes one course of: its name, the classes the file runs on it, and its courses (by index into
    // the file's courses) with the leg each is allowed on (null = any).
    private sealed record CourseUnit(string Name, List<string> Classes, List<UnitEntry> Entries);

    private readonly record struct UnitEntry(int Item, int? Leg);

    /// <summary>
    /// The 3.0 <c>&lt;ClassCourseAssignment&gt;</c>s as units: each class with the courses it runs — the <c>CourseName</c>
    /// (in its <c>CourseFamily</c> when both are given), else every course of the <c>CourseFamily</c> — and the legs
    /// (<c>AllowedOnLeg</c>, one entry per leg; none = any leg). Classes with the same courses on the same legs are one
    /// unit, named by the family its courses share, else by its only course, else by its first class. A class naming no
    /// course of the file is left out.
    /// </summary>
    private static List<CourseUnit> ClassUnitsV3(XElement data, IReadOnlyList<CourseItem> items)
    {
        var classOrder = new List<string>();
        var entriesByClass = new Dictionary<string, List<UnitEntry>>(TextKey.Comparer);
        foreach (var assignment in data.Elements().Where(e => LocalNameIs(e, "ClassCourseAssignment")))
        {
            var className = Trim(ChildValue(assignment, "ClassName"));
            if (className.Length == 0)
                continue;
            var courseName = Trim(ChildValue(assignment, "CourseName"));
            var family = Trim(ChildValue(assignment, "CourseFamily"));
            // The course by its name (in the named family when several share it); else every course of the family —
            // the CourseFamily given, or a CourseName that names a family rather than a course.
            var byName = Enumerable.Range(0, items.Count)
                .Where(i => courseName.Length > 0 && string.Equals(items[i].Name, courseName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (byName.Count > 1)
                byName = [byName.FirstOrDefault(i => string.Equals(items[i].Family, family, StringComparison.Ordinal), byName[0])];
            var familyName = family.Length > 0 ? family : courseName;
            var matched = byName.Count > 0
                ? byName
                : Enumerable.Range(0, items.Count)
                    .Where(i => familyName.Length > 0 && string.Equals(items[i].Family, familyName, StringComparison.Ordinal))
                    .ToList();
            if (matched.Count == 0)
                continue;

            var legs = assignment.Elements()
                .Where(e => LocalNameIs(e, "AllowedOnLeg"))
                .Select(e => ParseInt(e.Value))
                .Where(l => l is > 0)
                .Distinct()
                .ToList();
            if (legs.Count == 0)
                legs.Add(null);

            if (!entriesByClass.TryGetValue(className, out var entries))
            {
                entriesByClass[className] = entries = [];
                classOrder.Add(className);
            }
            foreach (var item in matched)
                foreach (var leg in legs)
                    if (!entries.Contains(new UnitEntry(item, leg)))
                        entries.Add(new UnitEntry(item, leg));
        }

        var units = new List<CourseUnit>();
        var bySignature = new Dictionary<string, CourseUnit>(StringComparer.Ordinal);
        foreach (var className in classOrder)
        {
            var entries = entriesByClass[className];
            var signature = string.Join(";", entries
                .OrderBy(e => e.Item).ThenBy(e => e.Leg ?? 0)
                .Select(e => $"{e.Item.ToString(CultureInfo.InvariantCulture)}@{(e.Leg ?? 0).ToString(CultureInfo.InvariantCulture)}"));
            if (bySignature.TryGetValue(signature, out var unit))
            {
                unit.Classes.Add(className);
                continue;
            }
            var families = entries.Select(e => items[e.Item].Family).Distinct(StringComparer.Ordinal).ToList();
            var distinctItems = entries.Select(e => e.Item).Distinct().ToList();
            var name = families.Count == 1 && families[0].Length > 0 ? families[0]
                : distinctItems.Count == 1 ? items[distinctItems[0]].Name
                : className;
            unit = new CourseUnit(name, [className], [.. entries]);
            bySignature[signature] = unit;
            units.Add(unit);
        }
        return units;
    }

    /// <summary>
    /// The 3.0 course assignments: a &lt;TeamCourseAssignment&gt; (team &lt;BibNumber&gt;, one
    /// &lt;TeamMemberCourseAssignment&gt; per leg with &lt;Leg&gt; — else the leg part of its own bib «101-2» — and the
    /// &lt;CourseName&gt; / &lt;CourseFamily&gt; it runs) and a &lt;PersonCourseAssignment&gt; (a runner's bib and
    /// course, as leg 1). The pick's key is the course name.
    /// </summary>
    private static IEnumerable<(string Family, string CourseName, VariationPick Pick)> ReadCourseAssignmentsV3(XElement data)
    {
        foreach (var team in data.Elements().Where(e => LocalNameIs(e, "TeamCourseAssignment")))
        {
            var teamNumber = LeadingNumber(ChildValue(team, "BibNumber"));
            foreach (var member in team.Elements().Where(e => LocalNameIs(e, "TeamMemberCourseAssignment")))
            {
                var courseName = Trim(ChildValue(member, "CourseName"));
                if (courseName.Length == 0)
                    continue;
                var number = teamNumber;
                var leg = ParseInt(ChildValue(member, "Leg"));
                if (SplitMemberBib(ChildValue(member, "BibNumber")) is { } bib)
                {
                    number ??= bib.Team;
                    leg ??= bib.Leg;
                }
                if (number is { } n && leg is { } l && l >= 1)
                    yield return (Trim(ChildValue(member, "CourseFamily")), courseName, new VariationPick(n, l, courseName, string.Empty));
            }
        }

        foreach (var person in data.Elements().Where(e => LocalNameIs(e, "PersonCourseAssignment")))
        {
            var courseName = Trim(ChildValue(person, "CourseName"));
            if (courseName.Length > 0 && LeadingNumber(ChildValue(person, "BibNumber")) is { } number)
                yield return (Trim(ChildValue(person, "CourseFamily")), courseName, new VariationPick(number, 1, courseName, string.Empty));
        }
    }

    // A team member's bib «101-2» / «101.2» / «101/2» → (101, 2); anything else → null.
    private static (int Team, int Leg)? SplitMemberBib(string? text)
    {
        var parts = Trim(text).Split(['-', '.', '/'], StringSplitOptions.TrimEntries);
        return parts.Length == 2
               && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var team)
               && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var leg)
               && team > 0 && leg > 0
            ? (team, leg)
            : null;
    }

    // The trailing part of a variant's course name past the family name and a separating '_' — e.g.
    // ("Ж18_естафета_розсіювання_A", "Ж18_естафета_розсіювання") → "A". Blank when the name doesn't extend the
    // family (then BuildCourse assigns A/B/… by order).
    private static string VariantSuffix(string courseName, string familyName)
    {
        if (familyName.Length > 0
            && courseName.Length > familyName.Length
            && courseName.StartsWith(familyName, StringComparison.OrdinalIgnoreCase))
        {
            var rest = courseName[familyName.Length..].TrimStart('_', ' ', '-');
            return rest;
        }
        return string.Empty;
    }

    // --- Course / variant assembly (shared by both standards)

    // A single running order read from the file, before de-duplication: its file-supplied name (may be blank), the
    // key the file's assignments refer to it by (2.0.3 variation id, 3.0 course name), its control codes in order,
    // and its stated length/climb; plus its «mixed» pattern when the file gives a choice (3.0) and its name / family as
    // the file wrote them (kept on the stored variant for the IOF export).
    private readonly record struct ParsedVariation(
        string Name, string Key, IReadOnlyList<string> Codes, int? Length, int? Climb,
        string? Pattern = null, string? SourceName = null, string? SourceFamily = null, int? Leg = null);

    // One assignment read from the file: number + leg → the variation with this key (or, failing that, this name).
    private readonly record struct VariationPick(int Number, int Leg, string Key, string Name);

    /// <summary>
    /// Turns the raw variations read for one course/family into an <see cref="IofCourse"/>.
    /// <list type="bullet">
    ///   <item><c>Variants</c> — the distinct running orders: variations with an <b>identical</b> control-code
    ///   sequence (trimmed, case-insensitive, start/finish excluded) are collapsed to the first, since only genuinely
    ///   distinct orders count as scatter variants. A single distinct order leaves it empty (an ordinary course).</item>
    ///   <item><c>AllVariants</c> — every variation, nothing collapsed (a relay's «1AAAAA» and «4AAAAA» stay apart even
    ///   when they run the same controls); empty when the file has fewer than two.</item>
    ///   <item><c>TeamCombinations</c> — the file's number/leg assignments, resolved to those codes.</item>
    /// </list>
    /// A variation is coded by its file name when present and unique, else A/B/C… by order — the distinct ones first,
    /// so their codes don't depend on the repeats. The course's own codes/length/climb mirror the first variation.
    /// </summary>
    private static IofCourse BuildCourse(
        string name, IReadOnlyList<ParsedVariation> variations, IReadOnlySet<string> startFinishCodes,
        IReadOnlyList<VariationPick> picks, IReadOnlyList<string> classes)
    {
        // Normalise each running order first: drop any start/finish box that isn't the very first or last
        // code (some exports scatter S/F markers mid-course), then collapse consecutive duplicate codes.
        // So "31 32 S1 F1 32 33" → "31 32 33". Variations left with no codes at all are dropped.
        variations = variations
            .Select(v => v with { Codes = CleanCourseCodes(v.Codes, startFinishCodes) })
            .Where(v => v.Codes.Count > 0)
            .ToList();
        if (variations.Count == 0)
            return new IofCourse { Name = name, ControlCodes = [], Classes = classes };

        // The distinct RUNNING sequences (start/finish markers excluded), first seen kept: two variations that differ
        // only by whether they list the start/finish box are the same running order, not distinct petals.
        var distinct = new List<int>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < variations.Count; i++)
        {
            var running = variations[i].Codes.Where(c => !startFinishCodes.Contains(c));
            if (seen.Add(string.Join(" ", running).ToUpperInvariant()))
                distinct.Add(i);
        }

        var first = variations[0];
        if (variations.Count == 1)
            return new IofCourse
            {
                Name = name, Length = first.Length, Climb = first.Climb, ControlCodes = first.Codes, Pattern = first.Pattern,
                Classes = classes
            };

        // Codes: the file name when non-blank and not already used, else the next letter A, B, C… (skipping any
        // letter a file name already took). Distinct orders are coded first, then the repeats.
        var codes = new string[variations.Count];
        var usedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var letter = 0;
        string NextCode(ParsedVariation v)
        {
            if (v.Name.Length > 0 && usedCodes.Add(v.Name))
                return v.Name;
            string code;
            do { code = NextLetter(letter++); } while (!usedCodes.Add(code));
            return code;
        }
        foreach (var i in distinct)
            codes[i] = NextCode(variations[i]);
        for (var i = 0; i < variations.Count; i++)
            codes[i] ??= NextCode(variations[i]);

        IofCourseVariant Variant(int i) =>
            new(codes[i], variations[i].Codes, variations[i].Length, variations[i].Climb)
            {
                SourceName = variations[i].SourceName,
                SourceFamily = variations[i].SourceFamily,
                Leg = variations[i].Leg
            };

        return new IofCourse
        {
            Name = name,
            Length = first.Length,
            Climb = first.Climb,
            ControlCodes = first.Codes,
            Variants = distinct.Count > 1 ? distinct.Select(Variant).ToList() : [],
            AllVariants = Enumerable.Range(0, variations.Count).Select(Variant).ToList(),
            TeamCombinations = Combinations(picks, variations, codes),
            Classes = classes
        };
    }

    // The file's assignments as number → legs, each leg resolved to a variation code: by the variation's key (2.0.3 id,
    // 3.0 course name), else by its name; an unknown one keeps the name the file gave (so the import can report it).
    // The first assignment of a number's leg wins; numbers in file order, legs in leg order.
    private static IReadOnlyList<IofTeamCombination> Combinations(
        IReadOnlyList<VariationPick> picks, IReadOnlyList<ParsedVariation> variations, IReadOnlyList<string> codes)
    {
        if (picks.Count == 0)
            return [];
        var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byCode = new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < variations.Count; i++)
            if (variations[i].Key.Length > 0)
                byKey.TryAdd(variations[i].Key, codes[i]);

        var result = new List<IofTeamCombination>();
        foreach (var number in picks.GroupBy(p => p.Number))
        {
            var legs = new List<IofLegVariant>();
            foreach (var pick in number.GroupBy(p => p.Leg).OrderBy(g => g.Key).Select(g => g.First()))
            {
                var code = byKey.TryGetValue(pick.Key, out var c) ? c
                    : byCode.TryGetValue(pick.Name, out var named) ? named
                    : pick.Name;
                if (code.Length > 0)
                    legs.Add(new IofLegVariant(pick.Leg, code));
            }
            if (legs.Count > 0)
                result.Add(new IofTeamCombination(number.Key, legs));
        }
        return result;
    }

    /// <summary>
    /// Cleans one running order for storage: removes every start/finish code that is <b>not</b> the first or
    /// last code (interior S/F markers some exports emit between real controls), then collapses runs of the
    /// same code left behind. Example: <c>31 32 S1 F1 32 33</c> → <c>31 32 33</c>. A leading start / trailing
    /// finish box is preserved (downstream scoring filters those out by day start/finish code anyway).
    /// </summary>
    private static IReadOnlyList<string> CleanCourseCodes(
        IReadOnlyList<string> codes, IReadOnlySet<string> startFinishCodes)
    {
        var kept = new List<string>(codes.Count);
        for (var i = 0; i < codes.Count; i++)
        {
            var isEdge = i == 0 || i == codes.Count - 1;
            if (!isEdge && startFinishCodes.Contains(codes[i]))
                continue; // drop an interior start/finish marker

            // Collapse consecutive duplicates (they arise once the interior S/F between two equal codes is gone).
            if (kept.Count > 0 && string.Equals(kept[^1], codes[i], StringComparison.OrdinalIgnoreCase))
                continue;

            kept.Add(codes[i]);
        }
        return kept;
    }

    // A, B, …, Z, AA, AB, … for the given 0-based index (fallback variant code when the file names none).
    private static string NextLetter(int index)
    {
        var sb = new System.Text.StringBuilder();
        index++;
        while (index > 0)
        {
            index--;
            sb.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }
        return sb.ToString();
    }

    private static ControlPointType MapV3Type(string? type) => type switch
    {
        "Start" => ControlPointType.Start,
        "Finish" => ControlPointType.Finish,
        _ => ControlPointType.Regular
    };

    // --- Shared helpers

    private static int? ReadScale(XElement data)
    {
        var map = Child(data, "Map");
        return ParseInt(map is null ? null : ChildValue(map, "Scale"));
    }

    private static void AddCode(List<string> codes, string code)
    {
        if (!string.IsNullOrEmpty(code))
            codes.Add(code);
    }

    /// <summary>
    /// Inverse spherical Web Mercator (EPSG:3857) → WGS-84 degrees. OCAD exports control
    /// positions in this projection, which is what the v3.0 lng/lat round-trips to as well.
    /// </summary>
    private static (double lat, double lon) WebMercatorToWgs84(double x, double y)
    {
        const double r = 6378137.0; // WGS-84 equatorial radius used by EPSG:3857
        var lon = (x / r) * (180.0 / Math.PI);
        var lat = (2.0 * Math.Atan(Math.Exp(y / r)) - Math.PI / 2.0) * (180.0 / Math.PI);
        return (lat, lon);
    }

    private static bool LocalNameIs(XElement element, string name) =>
        string.Equals(element.Name.LocalName, name, StringComparison.Ordinal);

    private static string LocalName(XElement element) => element.Name.LocalName;

    private static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => LocalNameIs(e, localName));

    private static string? ChildValue(XElement parent, string localName) =>
        Child(parent, localName)?.Value;

    private static string Trim(string? value) => value?.Trim() ?? string.Empty;

    // The leading digits of a number field («101», « 101 », «101A») as a positive number; null otherwise.
    private static int? LeadingNumber(string? text)
    {
        var digits = new string(Trim(text).TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }

    private static int? ParseInt(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    // A length / climb in metres: xsd:double in IOF 3.0 («3420.0», «4.5»), rounded to whole metres.
    private static int? ParseMetres(string? value) =>
        ParseDouble(value) is { } d && double.IsFinite(d) && Math.Abs(d) < int.MaxValue
            ? (int)Math.Round(d, MidpointRounding.AwayFromZero)
            : null;

    private static double? ParseDouble(string? value) =>
        double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d
            : null;
}
