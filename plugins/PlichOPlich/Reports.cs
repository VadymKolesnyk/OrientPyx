using System.Globalization;
using OrientPyx.Plugins.Sdk;
using PlichOPlich.Rules;

namespace PlichOPlich;

/// <summary>Texts shared by the reports.</summary>
internal static class ReportText
{
    /// <summary>A number of points as printed: «290», «92,5».</summary>
    public static string Num(decimal value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    public static string School(ReportContext ctx, string school) =>
        school.Length > 0 ? school : ctx.Text("report.noSchool");

    public static string Age(ReportContext ctx, AgeGroup age) =>
        string.Format(CultureInfo.CurrentCulture, ctx.Text("report.ageGroup"), GroupNames.Label(age));

    public static string Issue(ReportContext ctx, Issue issue) =>
        string.Format(CultureInfo.CurrentCulture, ctx.Text(issue.Key), issue.Args) + $" (п. {issue.Paragraph})";

    public static string Discipline(ReportContext ctx, string id) => id switch
    {
        "plich.set" => ctx.Text("name.set"),
        "plich.choice" => ctx.Text("name.choice"),
        RelayDiscipline.RelayId => ctx.Text("name.relay"),
        "SetCourse" => ctx.Text("report.builtin.set"),
        "ScoreByCount" => ctx.Text("report.builtin.choice"),
        _ => id
    };

    public static string Notes(ReportContext ctx, Stage stage)
    {
        var notes = new List<string>();
        if (stage.UnknownExclusions.Count > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, ctx.Text("report.unknownExclusions"),
                string.Join(", ", stage.UnknownExclusions)));
        if (stage.MixedSchoolTeams.Count > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, ctx.Text("report.mixedSchools"),
                string.Join(", ", stage.MixedSchoolTeams)));
        if (stage.OtherGroups.Count > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, ctx.Text("report.otherGroups"),
                string.Join(", ", stage.OtherGroups.Select(g => $"{g.Group} ({g.Count})"))));
        return string.Join(" ", notes);
    }
}

/// <summary>
/// «Мандатна перевірка»: the stage application of each school per age group — the head-count of every group of
/// participants and the warnings of пп. 1.4–1.9, 2.2–2.3 (whether a team is taken out of the scoring is the
/// commission's call: the «Поза заліком» table on the plugin's page).
/// </summary>
public sealed class AdmissionReport : Report
{
    public override string Id => "plich.admission";

    public override string Name => "report.admission";

    public override string Description => "report.admission.description";

    public override IEnumerable<SettingDef> Settings =>
        [Setting.Bool("onlyProblems", "report.onlyProblems", defaultValue: false, scope: SettingScope.Competition)];

    public override ReportDocument Build(ReportContext ctx)
    {
        var onlyProblems = ctx.Setting<bool>("onlyProblems");
        var stage = ctx.Day is { } day ? Stage.Of(day) : null;
        var sections = new List<ReportSection>();
        foreach (var age in stage?.Ages ?? [])
        {
            var rows = new List<ReportRow>();
            foreach (var team in stage!.Teams.Where(t => t.Age == age))
            {
                var issues = team.Issues;
                var children = team.Members
                    .Select(m => (Entry: m, Issues: Admission.Child(m)))
                    .OrderBy(m => GroupNames.Sections(age).ToList().IndexOf(m.Entry.Class!.Section))
                    .ThenBy(m => m.Entry.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                var clean = issues.Count == 0 && children.All(c => c.Issues.Count == 0);
                if (onlyProblems && clean)
                    continue;

                var summary = clean
                    ? ctx.Text("report.noRemarks")
                    : string.Join("; ", issues.Select(i => ReportText.Issue(ctx, i)));
                if (team.OutOfScoring)
                    summary = string.Join("; ", new[] { ctx.Text("report.outOfScoring"), summary }.Where(s => s.Length > 0));
                rows.Add(ReportRow.Caption(ReportText.School(ctx, team.School), Counts(ctx, age, team.Members),
                    null, null, summary));
                foreach (var (entry, childIssues) in children)
                {
                    if (onlyProblems && childIssues.Count == 0)
                        continue;
                    rows.Add(ReportRow.Sub(entry.Name, entry.Group,
                        entry.Gender switch { Sex.Male => "Ч", Sex.Female => "Ж", _ => null },
                        entry.Grade, string.Join("; ", childIssues.Select(i => ReportText.Issue(ctx, i)))));
                }
            }
            if (rows.Count == 0)
                rows.Add(new ReportRow(ctx.Text("report.allGood"), null, null, null, null));
            sections.Add(new ReportSection
            {
                Title = ReportText.Age(ctx, age),
                Rows = rows
            });
        }
        if (stage is not null && ReportText.Notes(ctx, stage) is { Length: > 0 } notes)
            sections.Add(new ReportSection { Title = ctx.Text("report.notes"), Note = notes });

        return new ReportDocument
        {
            Title = ctx.Text("report.admission"),
            Landscape = true,
            Columns =
            [
                new ReportColumn("report.col.schoolOrChild") { Wrap = true },
                new ReportColumn("report.col.group"),
                new ReportColumn("report.col.gender"),
                new ReportColumn("report.col.grade"),
                new ReportColumn("report.col.remarks") { Wrap = true },
            ],
            Sections = sections
        };
    }

    // «5-6: 3 (Ж 1) · 7-8: 2 (Ж 1) · 9: 0»
    private static string Counts(ReportContext ctx, AgeGroup age, IReadOnlyCollection<Entry> members) =>
        string.Join(" · ", GroupNames.Sections(age).Select(section =>
        {
            var inSection = members.Where(m => m.Class?.Section == section).ToList();
            return string.Format(CultureInfo.CurrentCulture, ctx.Text("report.count"), section, inSection.Count,
                inSection.Count(m => m.Gender == Sex.Female));
        }));
}

/// <summary>
/// «Загальнокомандний залік етапу»: per age group, each school's best personal results in every discipline of the
/// day (6 for 5–9, 4 for 9–12, regardless of the protocol) and best relay teams (3 and 2); an empty position is 0. Their sum, the place by the sum
/// and п. 5.9; the teams taken out of the scoring follow without a place.
/// </summary>
public sealed class StageReport : Report
{
    public override string Id => "plich.stage";

    public override string Name => "report.stage.name";

    public override string Description => "report.stage.description";

    public override ReportDocument Build(ReportContext ctx)
    {
        return StageDocument.Build(ctx, ctx.Day is { } day ? Stage.Of(day) : null, "report.stage.name", severalDays: false);
    }
}

/// <summary>
/// «Залік за всі дні»: a stage whose disciplines are held on several days of the program — the sum of every day's
/// team scoring (п. 5.2), a tie broken over the counted results of all the days (п. 5.9).
/// </summary>
public sealed class TotalReport : Report
{
    public override string Id => "plich.total";

    public override string Name => "report.total.name";

    public override string Description => "report.total.description";

    public override ReportScope Scope => ReportScope.Competition;

    public override ReportDocument Build(ReportContext ctx) =>
        StageDocument.Build(ctx, Stage.OverDays(ctx.Days), "report.total.name", severalDays: true);
}

/// <summary>The document of a team scoring: per age group the schools by place, each over its counted results.</summary>
internal static class StageDocument
{
    public static ReportDocument Build(ReportContext ctx, Stage? stage, string titleKey, bool severalDays)
    {
        var several = severalDays || stage?.Disciplines.Count > 1;
        var sections = new List<ReportSection>();
        foreach (var age in stage?.Ages ?? [])
        {
            var rows = new List<ReportRow>();
            foreach (var (team, place) in stage!.Ranked(age))
            {
                rows.Add(ReportRow.Caption(place?.ToString(CultureInfo.CurrentCulture) ?? ctx.Text("report.outShort"),
                    ReportText.School(ctx, team.School), null, null, ReportText.Num(team.Total)));
                foreach (var (day, discipline, counted) in team.Disciplines)
                    foreach (var result in counted)
                        rows.Add(ReportRow.Sub(null,
                            result?.Name ?? "—",
                            several ? $"{result?.Group} · {Of(ctx, day, discipline, severalDays)}".TrimStart(' ', '·')
                                : result?.Group,
                            result?.Place,
                            ReportText.Num(result?.Points ?? 0m)));
            }
            sections.Add(new ReportSection
            {
                Title = ReportText.Age(ctx, age),
                Subtitle = Counted(ctx, stage, age),
                Note = stage.Teams.Any(t => t.Age == age && t.OutOfScoring) ? ctx.Text("report.outNote") : string.Empty,
                Rows = rows
            });
        }
        if (stage is not null && ReportText.Notes(ctx, stage) is { Length: > 0 } notes)
            sections.Add(new ReportSection { Title = ctx.Text("report.notes"), Note = notes });

        return new ReportDocument
        {
            Title = ctx.Text(titleKey),
            Subtitle = stage is null ? string.Empty
                : string.Join(", ", stage.Disciplines.Select(d => ReportText.Discipline(ctx, d))),
            Columns =
            [
                new ReportColumn("report.col.place"),
                new ReportColumn("report.col.schoolOrChild") { Wrap = true },
                new ReportColumn("report.col.group"),
                new ReportColumn("report.col.protocolPlace"),
                new ReportColumn("report.col.points"),
            ],
            Sections = sections
        };
    }

    private static string Of(ReportContext ctx, int day, string discipline, bool severalDays) => severalDays
        ? $"{string.Format(CultureInfo.CurrentCulture, ctx.Text("report.day"), day)}, {ReportText.Discipline(ctx, discipline)}"
        : ReportText.Discipline(ctx, discipline);

    // «Зараховується 6 кращих результатів у кожній дисципліні», for a relay — «… 3 кращі естафетні команди».
    private static string Counted(ReportContext ctx, Stage stage, AgeGroup age)
    {
        var disciplines = stage.Teams.Where(t => t.Age == age).SelectMany(t => t.Disciplines).Select(d => d.Discipline).ToList();
        var parts = new List<string>();
        if (disciplines.Any(d => d != RelayDiscipline.RelayId))
            parts.Add(string.Format(CultureInfo.CurrentCulture, ctx.Text("report.counted"), GroupNames.CountedResults(age)));
        if (disciplines.Contains(RelayDiscipline.RelayId))
            parts.Add(string.Format(CultureInfo.CurrentCulture, ctx.Text("report.countedRelay"), GroupNames.CountedRelayTeams(age)));
        return string.Join("; ", parts);
    }
}
