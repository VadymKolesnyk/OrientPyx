using System.Globalization;
using OrientPyx.Plugins.Sdk;
using OrientPyx.Plugins.Sdk.Toolkit;

namespace PlichOPlich.Rules;

// The rules of «Пліч-о-пліч» (Додаток №9, 2026–2027) as pure functions over simple values — no host, no
// contexts — so the disciplines, the reports and the tests share one implementation.

/// <summary>«Ч» / «Ж»: the protocol of a group, and a child's gender (field «Стать»).</summary>
public enum Sex
{
    Male,
    Female
}

/// <summary>The age group of the Заходи: 5–9 класи (groups 5-6, 7-8, 9) or 9–12 класи (groups 9-10, 11-12).</summary>
public enum AgeGroup
{
    Grades5To9,
    Grades9To12
}

/// <summary>What a strict group name says: the protocol (учні / учениці), the group of participants
/// («5-6», «7-8», «9», «9-10», «11-12») and the age group it belongs to. A mixed relay group has no protocol of its own
/// (<see cref="Protocol"/> null: pupils of both sexes run in it, п. 2.6).</summary>
public sealed record GroupClass(Sex? Protocol, string Section, AgeGroup Age);

/// <summary>The strict group names: «Ч5-6», «Ж5-6» … «Ч11-12», «Ж11-12».</summary>
public static class GroupNames
{
    private static readonly string[] Junior = ["5-6", "7-8", "9"];
    private static readonly string[] Senior = ["9-10", "11-12"];

    /// <summary>The groups of participants of an age group, in order.</summary>
    public static IReadOnlyList<string> Sections(AgeGroup age) => age == AgeGroup.Grades5To9 ? Junior : Senior;

    /// <summary>How many personal results count per discipline (п. 5.3): 6 for 5–9, 4 for 9–12.</summary>
    public static int CountedResults(AgeGroup age) => age == AgeGroup.Grades5To9 ? 6 : 4;

    /// <summary>How many relay teams count (п. 5.6): 3 for 5–9, 2 for 9–12.</summary>
    public static int CountedRelayTeams(AgeGroup age) => age == AgeGroup.Grades5To9 ? 3 : 2;

    /// <summary>At most this many people in a stage application (п. 2.2): 12 for 5–9, 8 for 9–12.</summary>
    public static int MaxTeam(AgeGroup age) => age == AgeGroup.Grades5To9 ? 12 : 8;

    /// <summary>The age group's name as printed: «5-9» / «9-12».</summary>
    public static string Label(AgeGroup age) => age == AgeGroup.Grades5To9 ? "5-9" : "9-12";

    /// <summary>Reads «5-9» / «9-12» (as typed in a table: spaces and the kind of dash do not matter).</summary>
    public static AgeGroup? ParseAge(string? text) => Normalize(text) switch
    {
        "5-9" => AgeGroup.Grades5To9,
        "9-12" => AgeGroup.Grades9To12,
        _ => null
    };

    /// <summary>The class of a strict group name; null for any other name. Case, spaces, the kind of dash and
    /// look-alike Latin/Cyrillic letters do not matter.</summary>
    public static GroupClass? Classify(string? name)
    {
        var key = Normalize(name);
        if (key.Length < 2)
            return null;
        Sex? protocol = key[0] switch
        {
            'Ч' => Sex.Male,
            'Ж' => Sex.Female,
            _ => null
        };
        if (protocol is null)
            return null;
        return ClassOf(protocol, key[1..]);
    }

    /// <summary>The class of a mixed relay group (п. 2.6): the group of participants alone («5-6») or after «Мікс» / «Mix»
    /// («Мікс5-6»); null for any other name.</summary>
    public static GroupClass? ClassifyRelay(string? name)
    {
        var key = Normalize(name);
        foreach (var prefix in RelayPrefixes)
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                return ClassOf(null, key[prefix.Length..]);
        return ClassOf(null, key);
    }

    private static readonly string[] RelayPrefixes = [TextKey.Of("Мікс"), TextKey.Of("Mix")];

    private static GroupClass? ClassOf(Sex? protocol, string section) =>
        Junior.Contains(section) ? new GroupClass(protocol, section, AgeGroup.Grades5To9)
        : Senior.Contains(section) ? new GroupClass(protocol, section, AgeGroup.Grades9To12)
        : null;

    /// <summary>The grades a group of participants admits (пп. 1.5, 1.7): 7–8 may run in «9», a 9th-grader in «9-10».</summary>
    public static (int Min, int Max) Grades(string section) => section switch
    {
        "5-6" => (5, 6),
        "7-8" => (7, 8),
        "9" => (7, 9),
        "9-10" => (9, 10),
        _ => (11, 12)
    };

    private static string Normalize(string? text)
    {
        var folded = TextKey.Of(text);
        var chars = folded.Where(c => !char.IsWhiteSpace(c))
            .Select(c => c is '‐' or '‑' or '‒' or '–' or '—' or '−' ? '-' : c);
        return new string(chars.ToArray());
    }
}

/// <summary>The participant fields the plugin reads.</summary>
public static class Fields
{
    public const string Gender = "gender";
    public const string Grade = "grade";

    /// <summary>«Ч» → male, «Ж» → female, anything else (blank, a typo) → null.</summary>
    public static Sex? SexOf(string? value) => TextKey.Of(value) switch
    {
        "Ч" => Sex.Male,
        "Ж" => Sex.Female,
        _ => null
    };

    /// <summary>The grade from «7», «7-А», «7 клас»: the leading number; null when there is none.</summary>
    public static int? GradeOf(string? value)
    {
        var digits = new string((value ?? string.Empty).Trim().TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var grade) ? grade : null;
    }
}

/// <summary>«Очки» for a place in a personal protocol (п. 5.4): a table «місце → очки» (by default 1 → 100, 2 → 95,
/// 3 → 90, 4 → 85), then minus a step (by default 1) for each further place, never below 0.</summary>
public static class PlacePoints
{
    public const string TableKey = "points";
    public const string StepKey = "step";

    public static readonly IReadOnlyList<TableColumnDef> Columns =
    [
        TableColumnDef.Number("place", "table.place"),
        TableColumnDef.Number("points", "table.points"),
    ];

    public static readonly TableValue Default = TableValue.FromRows(Columns,
        ["1", "100"], ["2", "95"], ["3", "90"], ["4", "85"]);

    public const decimal DefaultStep = 1m;

    /// <summary>A relay team's points are the table's for its place times this (п. 5.6).</summary>
    public const decimal RelayFactor = 2m;

    /// <summary>The points for <paramref name="place"/>: the table's value for it; past (or between) the listed
    /// places — the nearest listed place above minus <paramref name="step"/> per place; above the first — its value.
    /// A blank or unreadable table is the default one.</summary>
    public static decimal For(int place, TableValue? table, decimal step)
    {
        if (place < 1)
            return 0m;
        var rows = Rows(table);
        if (rows.Count == 0)
            rows = Rows(Default);
        if (step < 0)
            step = 0;

        var (fromPlace, fromPoints) = rows[0];
        foreach (var (p, points) in rows)
        {
            if (p > place)
                break;
            (fromPlace, fromPoints) = (p, points);
        }
        var value = place <= fromPlace ? fromPoints : fromPoints - step * (place - fromPlace);
        return Math.Max(0m, value);
    }

    private static List<(int Place, decimal Points)> Rows(TableValue? table)
    {
        var rows = new List<(int, decimal)>();
        if (table is null)
            return rows;
        for (var i = 0; i < table.Rows.Count; i++)
        {
            if (table.Number(i, "place") is not { } place || place < 1 || place != decimal.Truncate(place)
                || table.Number(i, "points") is not { } points)
                continue;
            rows.Add(((int)place, points));
        }
        return rows.GroupBy(r => r.Item1).Select(g => g.First()).OrderBy(r => r.Item1).ToList();
    }
}

/// <summary>A finding of the admission check: a key of the plugin's strings, the paragraph of the conditions it
/// refers to, and the values for the key's <c>{0}</c>, <c>{1}</c>.</summary>
public sealed record Issue(string Key, string Paragraph, params object[] Args);

/// <summary>One child of a stage application as the admission check sees it.</summary>
public sealed record Entry(string Name, string Group, GroupClass? Class, Sex? Gender, int? Grade);

/// <summary>The admission check (пп. 1.4–1.9, 2.2–2.3): warnings only — the plugin takes no one out of the scoring
/// itself.</summary>
public static class Admission
{
    /// <summary>What is wrong with one child's entry.</summary>
    public static IReadOnlyList<Issue> Child(Entry entry, bool relay = false)
    {
        var issues = new List<Issue>();
        if (entry.Class is not { } cls)
        {
            issues.Add(relay
                ? new Issue("issue.unknownRelayGroup", "2.6", entry.Group)
                : new Issue("issue.unknownGroup", "1.2", entry.Group));
            return issues;
        }
        if (entry.Gender is null)
            issues.Add(new Issue("issue.noGender", "1.1"));
        else if (entry.Gender == Sex.Male && cls.Protocol == Sex.Female)
            issues.Add(new Issue("issue.boyInGirls", "1.9"));

        if (entry.Grade is not { } grade)
            issues.Add(new Issue("issue.noGrade", "1.5"));
        else if (grade < 5)
            issues.Add(new Issue("issue.gradeTooLow", "1.4", grade));
        else
        {
            var (min, max) = GroupNames.Grades(cls.Section);
            if (grade < min || grade > max)
                issues.Add(new Issue("issue.gradeNotForGroup",
                    grade is 7 or 8 && cls.Age == AgeGroup.Grades9To12 ? "1.7" : "1.5", grade, cls.Section));
        }
        return issues;
    }

    /// <summary>Relay teams of one school in one group of participants (п. 2.7).</summary>
    public const int MaxRelayTeams = 2;

    /// <summary>What is wrong with a relay team (п. 2.5): two runners, a boy and a girl — a girl may run instead of the
    /// boy, so only a pair without a girl is wrong. A runner of unknown gender is reported on their own.</summary>
    public static IReadOnlyList<Issue> RelayTeam(string name, IReadOnlyCollection<Entry> runners)
    {
        var issues = new List<Issue>();
        if (runners.Count != 2)
            issues.Add(new Issue("issue.relayRunners", "2.5", name, runners.Count));
        if (runners.Count > 0 && runners.All(r => r.Gender == Sex.Male))
            issues.Add(new Issue("issue.relayNoGirl", "2.5", name));
        return issues;
    }

    /// <summary>The groups of participants a school has more than <see cref="MaxRelayTeams"/> relay teams in; one
    /// section per team in <paramref name="sections"/>.</summary>
    public static IReadOnlyList<Issue> RelayTeamCount(IEnumerable<string> sections) =>
        sections.GroupBy(s => s).Where(g => g.Count() > MaxRelayTeams)
            .Select(g => new Issue("issue.manyRelayTeams", "2.7", g.Key, g.Count())).ToList();

    /// <summary>What is wrong with a school's application in one age group (its children of that age group,
    /// «поза конкурсом» left out by the caller).</summary>
    public static IReadOnlyList<Issue> Team(AgeGroup age, IReadOnlyCollection<Entry> members)
    {
        var issues = new List<Issue>();
        foreach (var section in GroupNames.Sections(age))
        {
            var inSection = members.Where(m => m.Class?.Section == section).ToList();
            if (inSection.Count == 0)
                issues.Add(new Issue("issue.noSection", "2.3", section));
            else if (inSection.Count < 2)
                issues.Add(new Issue("issue.fewInSection", "2.3", section, inSection.Count));
            if (inSection.Count > 4)
                issues.Add(new Issue("issue.manyInSection", "2.2", section, inSection.Count));
            if (inSection.Count > 0 && !inSection.Any(m => m.Gender == Sex.Female))
                issues.Add(new Issue("issue.noGirl", "2.3", section));
        }
        if (members.Count > 0 && !members.Any(m => m.Gender == Sex.Male))
            issues.Add(new Issue("issue.noBoy", "1.1"));
        if (members.Count > GroupNames.MaxTeam(age))
            issues.Add(new Issue("issue.tooMany", "2.2", members.Count, GroupNames.MaxTeam(age)));
        if (age == AgeGroup.Grades5To9)
        {
            var grades78 = members.Count(m => m.Grade is 7 or 8);
            if (grades78 > 4)
                issues.Add(new Issue("issue.many78", "1.6", grades78));
        }
        return issues;
    }
}

/// <summary>A placed result of a school in one discipline — a child's personal one or a relay team's: the place in the
/// protocol and its «Очки».</summary>
public sealed record Scored(string Name, string Group, int Place, decimal Points);

/// <summary>The team scoring (пп. 5.2–5.4, 5.7, 5.9).</summary>
public static class TeamScoring
{
    /// <summary>The <paramref name="count"/> best results of a school (most points, then the better place,
    /// regardless of the protocol), padded with nulls — an empty scoring position is worth 0 (п. 5.7).</summary>
    public static IReadOnlyList<Scored?> Best(IEnumerable<Scored> results, int count)
    {
        var best = results
            .OrderByDescending(r => r.Points)
            .ThenBy(r => r.Place)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(count)
            .Cast<Scored?>()
            .ToList();
        while (best.Count < count)
            best.Add(null);
        return best;
    }

    /// <summary>
    /// Places teams: the ones in the scoring by <paramref name="total"/> (more first), a tie broken by the places
    /// in <paramref name="places"/> — more first places, then more second places … (п. 5.9); a full tie shares the
    /// place. The teams <paramref name="outOfScoring"/> follow, by total, without a place.
    /// </summary>
    public static IReadOnlyList<(T Team, int? Place)> Rank<T>(
        IEnumerable<T> teams, Func<T, decimal> total, Func<T, IEnumerable<int>> places, Func<T, bool> outOfScoring)
    {
        var all = teams.ToList();
        var order = Comparer<T>.Create((a, b) =>
        {
            var byTotal = total(b).CompareTo(total(a));
            return byTotal != 0 ? byTotal : ComparePlaces(places(a), places(b));
        });
        var ranked = Ranking.AssignPlaces(all.Where(t => !outOfScoring(t)), order)
            .Select(x => (x.Item, (int?)x.Place));
        var rest = all.Where(outOfScoring).OrderByDescending(total).Select(t => (t, (int?)null));
        return ranked.Concat(rest).ToList();
    }

    /// <summary>Negative when <paramref name="a"/> has the better places: more 1st places, then more 2nd …</summary>
    public static int ComparePlaces(IEnumerable<int> a, IEnumerable<int> b)
    {
        var countsA = a.GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        var countsB = b.GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        var max = countsA.Keys.Concat(countsB.Keys).DefaultIfEmpty(0).Max();
        for (var place = 1; place <= max; place++)
        {
            var diff = countsB.GetValueOrDefault(place).CompareTo(countsA.GetValueOrDefault(place));
            if (diff != 0)
                return diff;
        }
        return 0;
    }
}
