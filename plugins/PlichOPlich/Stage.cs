using OrientPyx.Plugins.Sdk;
using OrientPyx.Plugins.Sdk.Toolkit;
using PlichOPlich.Rules;

namespace PlichOPlich;

/// <summary>The teams the mandate commission took out of the team scoring of a stage: a day setting of
/// «Пліч-о-пліч: заданий напрямок» (школа + вікова група), read by the reports.</summary>
public static class OutOfScoring
{
    public const string Key = "outOfScoring";

    public static readonly IReadOnlyList<TableColumnDef> Columns =
    [
        TableColumnDef.Text("school", "table.school"),
        TableColumnDef.Text("age", "table.age"),
    ];

    /// <summary>The listed (school key, age group) pairs; a row with no school is skipped, a row with no (or an
    /// unreadable) age group takes the school out in both age groups.</summary>
    public static IReadOnlyList<(string School, AgeGroup? Age, string Written)> Read(TableValue? table)
    {
        var rows = new List<(string, AgeGroup?, string)>();
        if (table is null)
            return rows;
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var school = (table.Cell(i, "school") ?? string.Empty).Trim();
            if (school.Length == 0)
                continue;
            rows.Add((TextKey.Of(school), GroupNames.ParseAge(table.Cell(i, "age")), school));
        }
        return rows;
    }
}

/// <summary>One school's team in one age group on a stage.</summary>
public sealed class StageTeam
{
    public required string School { get; init; }
    public required string SchoolKey { get; init; }
    public required AgeGroup Age { get; init; }

    /// <summary>The stage application: the school's children of the age group on the day, «поза конкурсом» left out.</summary>
    public List<Entry> Members { get; } = [];

    /// <summary>The counted results per discipline (in day order), each padded to the count with nulls.</summary>
    public List<(string Discipline, IReadOnlyList<Scored?> Counted)> Disciplines { get; } = [];

    public bool OutOfScoring { get; set; }

    public IReadOnlyList<Issue> Issues => Admission.Team(Age, Members);

    public decimal Total => Disciplines.Sum(d => d.Counted.Sum(r => r?.Points ?? 0m));

    /// <summary>The places of the counted results (for the tie-break of п. 5.9).</summary>
    public IEnumerable<int> Places => Disciplines.SelectMany(d => d.Counted).OfType<Scored>().Select(r => r.Place);
}

/// <summary>A stage (one day) as the team scoring sees it.</summary>
public sealed class Stage
{
    public required ReportDay Day { get; init; }
    public required IReadOnlyList<StageTeam> Teams { get; init; }

    /// <summary>Children in groups that are not «Пліч-о-пліч» groups (relays left out): the group → its count.</summary>
    public required IReadOnlyList<(string Group, int Count)> OtherGroups { get; init; }

    /// <summary>Schools listed as «поза заліком» that have no team on the day (a typo in the table).</summary>
    public required IReadOnlyList<string> UnknownExclusions { get; init; }

    /// <summary>The disciplines of the day's «Пліч-о-пліч» groups, in day order (usually one).</summary>
    public required IReadOnlyList<string> Disciplines { get; init; }

    /// <summary>The teams of an age group placed: in the scoring by total and п. 5.9, then «поза заліком».</summary>
    public IReadOnlyList<(StageTeam Team, int? Place)> Ranked(AgeGroup age) =>
        TeamScoring.Rank(Teams.Where(t => t.Age == age), t => t.Total, t => t.Places, t => t.OutOfScoring);

    /// <summary>Builds the stage of <paramref name="day"/>.</summary>
    public static Stage Of(ReportDay day)
    {
        var settings = PluginSettings(day);
        var table = settings?.Get<TableValue>(PlacePoints.TableKey);
        var step = settings?.Get<decimal?>(PlacePoints.StepKey) ?? PlacePoints.DefaultStep;

        var teams = new Dictionary<(string, AgeGroup), StageTeam>();
        var results = new Dictionary<(string, AgeGroup, string), List<Scored>>();
        var disciplines = new List<string>();
        var other = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);

        foreach (var group in day.Groups)
        {
            if (group.Teams.Count > 0)
                continue;                                    // a relay — not covered
            var cls = GroupNames.Classify(group.Name);
            var inCompetition = group.Results.Where(r => !r.OutOfCompetition).ToList();
            if (cls is null)
            {
                if (inCompetition.Count > 0)
                    other[group.Name] = other.GetValueOrDefault(group.Name) + inCompetition.Count;
                continue;
            }
            if (!disciplines.Contains(group.Discipline))
                disciplines.Add(group.Discipline);

            foreach (var r in inCompetition)
            {
                var school = r.Participant.Club.Trim();
                var key = (TextKey.Of(school), cls.Age);
                if (!teams.TryGetValue(key, out var team))
                    teams[key] = team = new StageTeam { School = school, SchoolKey = key.Item1, Age = cls.Age };
                team.Members.Add(new Entry(r.Participant.FullName, group.Name, cls,
                    Fields.SexOf(r.Participant.Field(Fields.Gender)), Fields.GradeOf(r.Participant.Field(Fields.Grade))));

                if (r.Place is not { } place || r.Status != FinishStatus.Ok || r.UnrankedReason is not null)
                    continue;
                var points = r.Points ?? PlacePoints.For(place, table, step);
                var resultKey = (key.Item1, cls.Age, group.Discipline);
                if (!results.TryGetValue(resultKey, out var list))
                    results[resultKey] = list = [];
                list.Add(new Scored(r.Participant.FullName, group.Name, place, points));
            }
        }

        foreach (var team in teams.Values)
            foreach (var discipline in disciplines)
            {
                var own = results.GetValueOrDefault((team.SchoolKey, team.Age, discipline)) ?? [];
                // A discipline the age group did not run counts nothing (п. 3.5) — not a row of zeros.
                if (!day.Groups.Any(g => g.Discipline == discipline && GroupNames.Classify(g.Name)?.Age == team.Age))
                    continue;
                team.Disciplines.Add((discipline, TeamScoring.Best(own, GroupNames.CountedResults(team.Age))));
            }

        var unknown = new List<string>();
        foreach (var (school, age, written) in OutOfScoring.Read(settings?.Get<TableValue>(OutOfScoring.Key)))
        {
            var matched = teams.Values.Where(t => t.SchoolKey == school && (age is null || t.Age == age)).ToList();
            foreach (var team in matched)
                team.OutOfScoring = true;
            if (matched.Count == 0)
                unknown.Add(written);
        }

        return new Stage
        {
            Day = day,
            Teams = teams.Values.OrderBy(t => t.School, StringComparer.CurrentCultureIgnoreCase).ToList(),
            OtherGroups = other.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase).ToList(),
            UnknownExclusions = unknown,
            Disciplines = disciplines
        };
    }

    /// <summary>The plugin's settings on the day, as any of its groups on a «Пліч-о-пліч» discipline sees them
    /// (both disciplines share them); null when no group runs one.</summary>
    private static SettingValues? PluginSettings(ReportDay day) =>
        day.Groups.FirstOrDefault(g => g.Discipline.StartsWith("plich.", StringComparison.Ordinal))?.Settings;

    /// <summary>The age groups the day has teams in, in order.</summary>
    public IEnumerable<AgeGroup> Ages => Enum.GetValues<AgeGroup>().Where(a => Teams.Any(t => t.Age == a));
}
