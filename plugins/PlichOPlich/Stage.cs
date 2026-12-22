using System.Globalization;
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
    public List<(int Day, string Discipline, IReadOnlyList<Scored?> Counted)> Disciplines { get; } = [];

    public bool OutOfScoring { get; set; }

    /// <summary>The school's relay teams on the day: the group of participants and what is wrong with the team.</summary>
    public List<(string Section, IReadOnlyList<Issue> Issues)> RelayTeams { get; } = [];

    public IReadOnlyList<Issue> Issues =>
    [
        .. Admission.Team(Age, Members),
        .. Admission.RelayTeamCount(RelayTeams.Select(t => t.Section)),
        .. RelayTeams.SelectMany(t => t.Issues)
    ];

    public decimal Total => Disciplines.Sum(d => d.Counted.Sum(r => r?.Points ?? 0m));

    /// <summary>The places of the counted results (for the tie-break of п. 5.9).</summary>
    public IEnumerable<int> Places => Disciplines.SelectMany(d => d.Counted).OfType<Scored>().Select(r => r.Place);
}

/// <summary>A stage as the team scoring sees it: one day (<see cref="Of"/>) or a stage held over several days of the
/// program (<see cref="OverDays"/>).</summary>
public sealed class Stage
{
    public required IReadOnlyList<StageTeam> Teams { get; init; }

    /// <summary>Children in groups that are not «Пліч-о-пліч» groups (other relays left out): the group → its count.</summary>
    public required IReadOnlyList<(string Group, int Count)> OtherGroups { get; init; }

    /// <summary>Relay teams with runners of different schools: they score for none.</summary>
    public required IReadOnlyList<string> MixedSchoolTeams { get; init; }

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
        var mixedSchools = new List<string>();

        StageTeam TeamOf(string school, AgeGroup age)
        {
            var key = (TextKey.Of(school), age);
            if (!teams.TryGetValue(key, out var team))
                teams[key] = team = new StageTeam { School = school, SchoolKey = key.Item1, Age = age };
            return team;
        }

        void AddResult(StageTeam team, string discipline, Scored result)
        {
            var key = (team.SchoolKey, team.Age, discipline);
            if (!results.TryGetValue(key, out var list))
                results[key] = list = [];
            list.Add(result);
        }

        foreach (var group in day.Groups)
        {
            var isRelay = group.Discipline == RelayDiscipline.RelayId;
            if (group.Teams.Count > 0 && !isRelay)
                continue;                                    // another relay — not covered
            var cls = ClassOf(group);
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
                var team = TeamOf(r.Participant.Club.Trim(), cls.Age);
                team.Members.Add(EntryOf(r.Participant, group.Name, cls));

                if (isRelay)
                    continue;                                // the team scores, not its runners
                if (r.Place is not { } place || r.Status != FinishStatus.Ok || r.UnrankedReason is not null)
                    continue;
                var points = r.Points ?? PlacePoints.For(place, table, step);
                AddResult(team, group.Discipline, new Scored(r.Participant.FullName, group.Name, place, points));
            }

            if (!isRelay)
                continue;
            foreach (var relay in group.Teams.Where(t => !t.OutOfCompetition))
            {
                var runners = relay.Legs.OfType<ReportResult>().Select(l => l.Participant).ToList();
                if (runners.Count == 0)
                    continue;
                var name = relay.Name.Trim() is { Length: > 0 } written ? written
                    : relay.Number > 0 ? relay.Number.ToString(CultureInfo.CurrentCulture) : "—";
                if (runners.Select(p => TextKey.Of(p.Club)).Distinct().Count() > 1)
                {
                    mixedSchools.Add($"{name} ({group.Name})");
                    continue;
                }
                var team = TeamOf(runners[0].Club.Trim(), cls.Age);
                team.RelayTeams.Add((cls.Section,
                    Admission.RelayTeam(name, runners.Select(p => EntryOf(p, group.Name, cls)).ToList())));
                if (relay.Place is not { } place || relay.Status != FinishStatus.Ok)
                    continue;
                var points = relay.Points ?? PlacePoints.RelayFactor * PlacePoints.For(place, table, step);
                AddResult(team, group.Discipline, new Scored(
                    $"{name}: {string.Join(", ", runners.Select(p => p.FullName))}", group.Name, place, points));
            }
        }

        foreach (var team in teams.Values)
            foreach (var discipline in disciplines)
            {
                var own = results.GetValueOrDefault((team.SchoolKey, team.Age, discipline)) ?? [];
                // A discipline the age group did not run counts nothing (п. 3.5) — not a row of zeros.
                if (!day.Groups.Any(g => g.Discipline == discipline && ClassOf(g)?.Age == team.Age))
                    continue;
                team.Disciplines.Add((day.Number, discipline, TeamScoring.Best(own, Counted(discipline, team.Age))));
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
            Teams = teams.Values.OrderBy(t => t.School, StringComparer.CurrentCultureIgnoreCase).ToList(),
            OtherGroups = other.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase).ToList(),
            MixedSchoolTeams = mixedSchools,
            UnknownExclusions = unknown,
            Disciplines = disciplines
        };
    }

    /// <summary>The stage held over several days (п. 5.2: its team scoring is the sum of its disciplines): every day with a
    /// «Пліч-о-пліч» discipline is scored on its own and a school's counted results are put together, so the total and the
    /// tie-break of п. 5.9 are over all of them. A school out of the scoring on one day is out of it.</summary>
    public static Stage OverDays(IEnumerable<ReportDay> days)
    {
        var stages = days.Where(d => PluginSettings(d) is not null).Select(Of).ToList();
        var teams = new List<StageTeam>();
        foreach (var same in stages.SelectMany(s => s.Teams).GroupBy(t => (t.SchoolKey, t.Age)))
        {
            var first = same.First();
            var team = new StageTeam
            {
                School = first.School, SchoolKey = first.SchoolKey, Age = first.Age, OutOfScoring = same.Any(t => t.OutOfScoring)
            };
            team.Disciplines.AddRange(same.SelectMany(t => t.Disciplines));
            teams.Add(team);
        }
        return new Stage
        {
            Teams = teams.OrderBy(t => t.School, StringComparer.CurrentCultureIgnoreCase).ToList(),
            OtherGroups = stages.SelectMany(s => s.OtherGroups).GroupBy(g => g.Group, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => (g.Key, g.Sum(x => x.Count))).ToList(),
            MixedSchoolTeams = stages.SelectMany(s => s.MixedSchoolTeams).Distinct().ToList(),
            UnknownExclusions = stages.SelectMany(s => s.UnknownExclusions).Distinct().ToList(),
            Disciplines = stages.SelectMany(s => s.Disciplines).Distinct().ToList()
        };
    }

    /// <summary>How many results of a discipline count for a school: relay teams (п. 5.6) or personal ones (п. 5.3).</summary>
    public static int Counted(string discipline, AgeGroup age) => discipline == RelayDiscipline.RelayId
        ? GroupNames.CountedRelayTeams(age)
        : GroupNames.CountedResults(age);

    private static GroupClass? ClassOf(ReportGroup group) => group.Discipline == RelayDiscipline.RelayId
        ? GroupNames.ClassifyRelay(group.Name)
        : GroupNames.Classify(group.Name);

    private static Entry EntryOf(ParticipantView participant, string group, GroupClass cls) =>
        new(participant.FullName, group, cls,
            Fields.SexOf(participant.Field(Fields.Gender)), Fields.GradeOf(participant.Field(Fields.Grade)));

    /// <summary>The plugin's settings on the day, as any of its groups on a «Пліч-о-пліч» discipline sees them
    /// (all the disciplines share them); null when no group runs one.</summary>
    private static SettingValues? PluginSettings(ReportDay day) =>
        day.Groups.FirstOrDefault(g => g.Discipline.StartsWith("plich.", StringComparison.Ordinal))?.Settings;

    /// <summary>The age groups the day has teams in, in order.</summary>
    public IEnumerable<AgeGroup> Ages => Enum.GetValues<AgeGroup>().Where(a => Teams.Any(t => t.Age == a));
}
