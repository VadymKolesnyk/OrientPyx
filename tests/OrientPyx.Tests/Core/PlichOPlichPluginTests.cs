using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>The «Пліч-о-пліч» plugin through the real results pipeline: «Очки» by place from the plugin's table (no
/// points rule), the «Допуск» column, the shared settings of the two disciplines and the three reports.</summary>
[Collection(AppCollection.Name)]
public sealed class PlichOPlichPluginTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    private static readonly DisciplineId Set = new("plich.set");
    private static readonly DisciplineId Choice = new("plich.choice");

    private static async Task<IDisposable> PluginOnAsync()
    {
        var catalog = Sp.GetRequiredService<IPluginCatalog>();
        var before = catalog.IsEnabled("plich");
        await catalog.SetEnabledAsync("plich", true);
        var localization = Sp.GetRequiredService<ILocalizationService>();
        foreach (var (culture, strings) in catalog.Plugins.Single(p => p.Info.Id == "plich").Strings)
            localization.AddOverlay(culture, "plich", strings);
        return new Restore(() => catalog.SetEnabledAsync("plich", before));
    }

    private sealed class Restore(Func<Task> restore) : IDisposable
    {
        public void Dispose() => restore().GetAwaiter().GetResult();
    }

    private static PluginReportLabels Labels() =>
        new("Головний суддя", "Головний секретар", "Журі", "П/З: OrientPyx", "Згенеровано", "Сторінка",
            Sp.GetRequiredService<ILocalizationService>().Get);

    private static async Task<Guid> ClubAsync(CompetitionBuilder c, string name)
    {
        var club = new Club { Name = name };
        await Store.AddClubAsync(c.Folder, club);
        return club.Id;
    }

    private static async Task RunnerAsync(CompetitionBuilder c, string name, string group, Guid club, string gender, int grade,
        TimeSpan finish, int number)
    {
        var chip = (7000 + number).ToString();
        var p = await c.AddRunnerAsync(name, number.ToString(), chip, group, T(10, 0), x => x.ClubId = club);
        await Store.SetParticipantFieldValueAsync(c.Folder, p.Id, "gender", gender);
        await Store.SetParticipantFieldValueAsync(c.Folder, p.Id, "grade", grade.ToString());
        await c.AddReadoutAsync(1, chip, "31", T(10, 0), finish);
    }

    /// <summary>Two schools on a set-course stage in groups Ч5-6 / Ж5-6.</summary>
    private static async Task<CompetitionBuilder> StageAsync(string id, DisciplineId discipline)
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next(id), discipline: discipline);
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч5-6", "31");
        await c.AddGroupAsync("Ж5-6", "31");
        var a = await ClubAsync(c, "Ліцей №1");
        var b = await ClubAsync(c, "Гімназія №2");
        await RunnerAsync(c, "А Перший", "Ч5-6", a, "Ч", 5, T(10, 20), 1);
        await RunnerAsync(c, "Б Другий", "Ч5-6", b, "Ч", 6, T(10, 21), 2);
        await RunnerAsync(c, "А Третій", "Ч5-6", a, "Ж", 6, T(10, 22), 3);   // a girl in the boys' protocol — fine
        await RunnerAsync(c, "А Учениця", "Ж5-6", a, "Ж", 5, T(10, 25), 4);
        await RunnerAsync(c, "Б Учениця", "Ж5-6", b, "Ж", 7, T(10, 26), 5);  // grade 7 in 5-6 — п. 1.5
        await c.SelectAsync();
        await Editor.EnsurePluginFieldsAsync();
        return c;
    }

    [Fact]
    public async Task SetCourse_GivesPointsByPlaceWithoutARule_AndFlagsAdmission()
    {
        using var _ = await PluginOnAsync();
        var c = await StageAsync("plset", Set);

        var r = await c.ResultsAsync();
        Assert.Equal(100m, r["А Перший"].Points);
        Assert.Equal(95m, r["Б Другий"].Points);
        Assert.Equal(90m, r["А Третій"].Points);
        Assert.Equal(100m, r["А Учениця"].Points);
        Assert.Equal(95m, r["Б Учениця"].Points);
        Assert.Equal(2, r["Б Учениця"].Place);                          // a warning only — the place is kept
        Assert.Equal("п. 1.5", r["Б Учениця"].Extra["admission"]);
        Assert.False(r["А Третій"].Extra.ContainsKey("admission"));
    }

    [Fact]
    public async Task EditedTable_IsSharedByTheChoiceDiscipline()
    {
        using var _ = await PluginOnAsync();
        var c = await StageAsync("plchoice", Choice);
        var table = TableValue.FromRows(PlichOPlich.Rules.PlacePoints.Columns, ["1", "10"], ["2", "8"]);
        // Saved through the sharing discipline — stored under the owner, read by both.
        await Editor.SaveDisciplineSettingsAsync(c.Day(1).Id, Choice,
            new Dictionary<string, object?> { ["points"] = table, ["step"] = 3m });

        var r = await c.ResultsAsync();
        Assert.Equal(10m, r["А Перший"].Points);
        Assert.Equal(8m, r["Б Другий"].Points);
        Assert.Equal(5m, r["А Третій"].Points);

        var strategies = Sp.GetRequiredService<IDisciplineStrategyProvider>();
        Assert.Equal(Set, strategies.For(Choice).SettingsOwnerId);
    }

    [Fact]
    public async Task Reports_AdmissionStageAndSeason()
    {
        using var _ = await PluginOnAsync();
        var c = await StageAsync("plrep", Set);

        var admission = await Editor.BuildPluginReportAsync("plich.admission", c.Day(1).Id, Labels());
        Assert.Null(admission.Error);
        var adm = admission.Document!;
        var junior = adm.Sections.First();
        var cells = junior.Rows.Select(row => string.Join("|", row.Cells)).ToList();
        // Neither school has groups 7-8 and 9 — п. 2.3 warnings; B's girl in 5-6 is grade 7 — п. 1.5.
        Assert.Contains(cells, x => x.StartsWith("Гімназія №2|") && x.Contains("немає жодного учасника в групі 7-8"));
        Assert.Contains(cells, x => x.StartsWith("Б Учениця|Ж5-6|Ж|7|") && x.Contains("(п. 1.5)"));

        var stage = await Editor.BuildPluginReportAsync("plich.stage", c.Day(1).Id, Labels());
        Assert.Null(stage.Error);
        var captions = stage.Document!.Sections.First().Rows
            .Where(row => row.Cells[0].Length > 0).Select(row => (row.Cells[0], row.Cells[1], row.Cells[4])).ToList();
        Assert.Equal([("1", "Ліцей №1", "290"), ("2", "Гімназія №2", "190")], captions);
        // Six counted positions per school (5–9), the empty ones worth 0.
        Assert.Equal(2 + 2 * 6, stage.Document.Sections.First().Rows.Count);

        // Taken out of the scoring by the commission: last, no place; the season counts that stage as 0.
        await Editor.SaveDisciplineSettingsAsync(c.Day(1).Id, Set, new Dictionary<string, object?>
        {
            ["outOfScoring"] = TableValue.FromRows(PlichOPlich.OutOfScoring.Columns, ["ліцей №1", "5-9"])
        });
        var stage2 = await Editor.BuildPluginReportAsync("plich.stage", c.Day(1).Id, Labels());
        var captions2 = stage2.Document!.Sections.First().Rows
            .Where(row => row.Cells[0].Length > 0).Select(row => (row.Cells[0], row.Cells[1])).ToList();
        Assert.Equal([("1", "Гімназія №2"), ("п/з", "Ліцей №1")], captions2);

        var season = await Editor.BuildPluginReportAsync("plich.season", null, Labels());
        Assert.Null(season.Error);
        var rows = season.Document!.Sections.Single().Rows.Select(row => string.Join("|", row.Cells)).ToList();
        Assert.Equal(["1|Гімназія №2|190|190", "2|Ліцей №1|п/з|0"], rows);
    }
}
