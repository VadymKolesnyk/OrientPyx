using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The plugin API 2 extensions, through the standard «Зважена естафета» plugin: a declared participant field is filled
/// by the participant import — from an XML element / attribute by name (UOF <c>&lt;Pol&gt;</c>, IOF <c>sex</c>) or a
/// CSV column — with the plugin's value translations (Р-59…Р-62); and a plugin report is built from the computed
/// results, laid out like a protocol and written to Word (Р-63…Р-66).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class PluginExtensionsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    private static async Task<IDisposable> PluginAsync(string id, bool enabled)
    {
        var catalog = Sp.GetRequiredService<IPluginCatalog>();
        var before = catalog.IsEnabled(id);
        await catalog.SetEnabledAsync(id, enabled);
        return new Restore(() => catalog.SetEnabledAsync(id, before));
    }

    private sealed class Restore(Func<Task> restore) : IDisposable
    {
        public void Dispose() => restore().GetAwaiter().GetResult();
    }

    private static string Sportsman(string name, string code, string pol) =>
        $"<Sportsman><FIO>{name}</FIO><FOUCode>{code}</FOUCode><Birthday>01.01.1990</Birthday>"
        + $"<Group>Ж21</Group><ProgEvent>1</ProgEvent>{(pol.Length > 0 ? $"<Pol>{pol}</Pol>" : "")}</Sportsman>";

    private static async Task<Dictionary<string, string>> FieldValuesAsync(CompetitionBuilder c, string key)
    {
        var store = Sp.GetRequiredService<IEventStore>();
        var names = (await store.GetParticipantsAsync(c.Folder)).ToDictionary(p => p.Id, p => p.FullName);
        return (await store.GetParticipantFieldValuesAsync(c.Folder))
            .Where(v => v.Key == key)
            .ToDictionary(v => names[v.ParticipantId], v => v.Value);
    }

    [Fact]
    public async Task Uof_PolFillsTheSystemSex_TheWeightedRelayReadsIt()
    {
        using var _ = await PluginAsync("weighted", true);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pfimp"));
        await c.SelectAsync();
        var data = new UofXmlParser().Parse("<UOFData>"
            + Sportsman("Іван Чоловік", "1", "1") + Sportsman("Марія Жінка", "2", "0") + Sportsman("Без Статі", "3", "")
            + "</UOFData>");
        Assert.Equal("0", data.Participants[1].Raw["Pol"]);

        // «Стать» is a system field (the plugin's «gender»): always there, not a checkbox of the import window.
        Assert.DoesNotContain(await Editor.GetImportFileFieldsAsync(data), f => f.Key == "gender");
        var field = Assert.Single(await Editor.GetCustomFieldsAsync(), f => f.Key == "gender");
        Assert.True(field.IsSystem);
        Assert.Null(field.PluginId);

        // «1»/«0» land as «Ч»/«Ж»; no Pol — the women's group gives «Ж».
        await Editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        var values = await FieldValuesAsync(c, "gender");
        Assert.Equal("Ч", values["Іван Чоловік"]);
        Assert.Equal("Ж", values["Марія Жінка"]);
        Assert.Equal("Ж", values["Без Статі"]);
    }

    [Fact]
    public async Task IofEntryList_SexAttributeFillsTheField()
    {
        using var _ = await PluginAsync("weighted", true);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pfiof"));
        await c.SelectAsync();
        var data = new UofXmlParser().Parse("""
            <EntryList xmlns="http://www.orienteering.org/datastandard/3.0">
              <PersonEntry><Person sex="F"><Name><Family>Коваль</Family><Given>Ольга</Given></Name></Person>
                <Class><Name>Ж21</Name></Class></PersonEntry>
              <PersonEntry><Person sex="M"><Name><Family>Коваль</Family><Given>Петро</Given></Name></Person>
                <Class><Name>Ч21</Name></Class></PersonEntry>
            </EntryList>
            """);

        Assert.Equal([OrientPyx.BusinessLogic.Enums.Sex.Female, OrientPyx.BusinessLogic.Enums.Sex.Male], data.Participants.Select(p => p.Sex));
        await Editor.ImportParticipantsAsync(data, false, ParticipantImportScope.AllDays);

        var values = await FieldValuesAsync(c, "gender");
        Assert.Equal("Ж", values["Коваль Ольга"]);
        Assert.Equal("Ч", values["Коваль Петро"]);
    }

    [Fact]
    public async Task Csv_SexIsATargetAndItsValuesAreRead()
    {
        using var _ = await PluginAsync("weighted", true);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pfcsv"));
        await c.SelectAsync();

        // The mapping window lists the system «Стать» and finds its column by any of its names.
        var gender = Assert.Single(await Editor.GetImportFieldsAsync(), f => f.Key == "gender");
        Assert.True(gender.Exists);
        Assert.True(gender.Field.IsSystem);
        Assert.True(gender.Matches("стать"));
        Assert.True(gender.Matches("POL"));
        Assert.True(gender.Matches("Gender"));
        Assert.False(gender.Matches("Група"));

        UofParticipant Row(string name, string code, string value) => new()
        {
            FullName = name, FsouCode = code, Group = "Ж21", DayNumbers = [1],
            Fields = new Dictionary<string, string> { ["gender"] = value }
        };
        var data = new UofParticipantData
        {
            Participants = [Row("Один", "11", "1"), Row("Два", "12", "female"), Row("Три", "13", "ж"), Row("Чотири", "14", "X"), Row("П'ять", "15", "")]
        };

        var preview = await Editor.PreviewParticipantImportAsync(data, ParticipantImportScope.AllDays);
        Assert.Equal("Стать", preview.FieldLabels["gender"]);

        await Editor.ImportParticipantsAsync(data, false, ParticipantImportScope.AllDays);
        var values = await FieldValuesAsync(c, "gender");
        Assert.Equal("Ч", values["Один"]);
        Assert.Equal("Ж", values["Два"]);
        Assert.Equal("Ж", values["Три"]);       // an option typed in another case — folded as on manual entry
        // Not a sex («X») or blank: nothing is stored, the women's group gives «Ж».
        Assert.Equal("Ж", values["Чотири"]);
        Assert.Equal("Ж", values["П'ять"]);
    }

    [Fact]
    public async Task Csv_SystemSex_TakesTheTranslationsOfASwitchedOnPlugin()
    {
        // «Пліч-о-пліч» declares «gender» with its own words («учениця» → «Ж»): the system «Стать» keeps them while it is on.
        using var _ = await PluginAsync("plich", true);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pfplich"));
        await c.SelectAsync();

        var gender = Assert.Single(await Editor.GetImportFieldsAsync(), f => f.Key == "gender");
        Assert.True(gender.Field.IsSystem);
        Assert.True(gender.Matches("Стать (Ч/Ж)"));
        Assert.Equal("Ж", gender.Translate("учениця"));

        UofParticipant Row(string name, string code, string value) => new()
        {
            FullName = name, FsouCode = code, Group = "Відкрита", DayNumbers = [1],
            Fields = new Dictionary<string, string> { ["gender"] = value }
        };
        var data = new UofParticipantData { Participants = [Row("Учень", "21", "хлопець"), Row("Учениця", "22", "дівчина"), Row("Учитель", "23", "чол")] };
        await Editor.ImportParticipantsAsync(data, false, ParticipantImportScope.AllDays);

        var values = await FieldValuesAsync(c, "gender");
        Assert.Equal("Ч", values["Учень"]);
        Assert.Equal("Ж", values["Учениця"]);
        Assert.Equal("Ч", values["Учитель"]);        // the system field's own words still read
    }

    [Fact]
    public async Task SwitchedOffPlugin_OffersNoFieldAndNoReport()
    {
        using var _ = await PluginAsync("weighted", false);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pfoff"));
        await c.SelectAsync();

        // Only the system «Стать» — nothing of the plugin's own.
        Assert.DoesNotContain(await Editor.GetImportFieldsAsync(), f => f.PluginName is not null);
        Assert.DoesNotContain(PluginReports.Enabled(Sp.GetRequiredService<IPluginCatalog>()), r => r.Id == "weighted.check");
        var output = await Editor.BuildPluginReportAsync("weighted.check", c.Day(1).Id, Labels());
        Assert.Null(output.Document);
        Assert.Null(output.Error);
    }

    [Fact]
    public async Task UserField_IsFilledFromAnXmlElementOfItsName()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pfuser"));
        await c.SelectAsync();
        // «Pol» is «Стать» (a system field): a user field takes another element's name.
        Assert.Null(await Editor.AddCustomFieldAsync("Pol", CustomFieldKind.Text, []));
        var field = await Editor.AddCustomFieldAsync("Birthday", CustomFieldKind.Text, []);
        Assert.NotNull(field);
        var data = new UofXmlParser().Parse("<UOFData>" + Sportsman("Хтось", "1", "1") + "</UOFData>");

        var found = Assert.Single(await Editor.GetImportFileFieldsAsync(data), f => f.Key == field.Key);
        Assert.True(found.Exists);
        Assert.Null(found.PluginName);
        await Editor.ImportParticipantsAsync(data with { FileFieldKeys = [field.Key] }, false, ParticipantImportScope.AllDays);
        Assert.Equal("01.01.1990", (await FieldValuesAsync(c, field.Key))["Хтось"]);
    }

    private static PluginReportLabels Labels()
    {
        var localization = Sp.GetRequiredService<ILocalizationService>();
        return new PluginReportLabels("Головний суддя", "Головний секретар", "Журі", "П/З: OrientPyx", "Згенеровано",
            "Сторінка", localization.Get);
    }

    [Fact]
    public async Task WeightedCheckReport_ListsTheRunnersWhoseKCannotBeFound()
    {
        using var _ = await PluginAsync("weighted", true);
        var catalog = Sp.GetRequiredService<IPluginCatalog>();
        var localization = Sp.GetRequiredService<ILocalizationService>();
        foreach (var (culture, strings) in catalog.Plugins.Single(p => p.Info.Id == "weighted").Strings)
            localization.AddOverlay(culture, "weighted", strings);

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("wrcheck"), discipline: new DisciplineId("weighted.relay"),
            date: new DateTimeOffset(2026, 6, 6, 0, 0, 0, CompetitionBuilder.Offset));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("W", "31", s => { s.LegCount = 2; s.MassStartTime = T(10, 0); });
        var born = new DateTimeOffset(1990, 5, 1, 0, 0, 0, TimeSpan.Zero);
        var man = await c.AddRunnerAsync("Man", "", "6011", "W", configure: p => p.BirthDate = born);
        var odd = await c.AddRunnerAsync("Odd", "", "6012", "W", configure: p => p.BirthDate = born);
        var noYear = await c.AddRunnerAsync("NoYear", "", "6021", "W", configure: p => p.BirthDate = null);
        await c.AddRunnerAsync("NoGender", "", "6022", "W", configure: p => p.BirthDate = born);
        var fine1 = await c.AddRunnerAsync("Fine1", "", "6031", "W", configure: p => p.BirthDate = born);
        var fine2 = await c.AddRunnerAsync("Fine2", "", "6032", "W", configure: p => p.BirthDate = born);
        await c.AddRelayTeamAsync("W", 601, "Odd team", 1, ("Man", 1), ("Odd", 2));
        await c.AddRelayTeamAsync("W", 602, "Missing", 1, ("NoYear", 1), ("NoGender", 2));
        await c.AddRelayTeamAsync("W", 603, "Fine", 1, ("Fine1", 1), ("Fine2", 2));
        await c.AddReadoutAsync(1, "6031", "31", null, T(10, 20));

        await c.SelectAsync();
        await Editor.EnsurePluginFieldsAsync();
        await Editor.SetParticipantFieldAsync(man.Id, "gender", "Ч");
        await Editor.SetParticipantFieldAsync(odd.Id, "gender", "M");          // the system «Стать» reads «M» as «Ч»
        await Editor.SetParticipantFieldAsync(noYear.Id, "gender", "Ж");
        await Editor.SetParticipantFieldAsync(fine1.Id, "gender", "Ч");
        await Editor.SetParticipantFieldAsync(fine2.Id, "gender", "Ж");

        var report = Assert.Single(PluginReports.Enabled(catalog), r => r.Id == "weighted.check");
        Assert.Equal(ReportScope.Day, report.Scope);
        Assert.Equal("Перевірка K (стать і рік народження)", localization.Get(report.NameKey));

        var output = await Editor.BuildPluginReportAsync("weighted.check", c.Day(1).Id, Labels());
        Assert.Null(output.Error);
        var doc = Assert.IsType<ResultProtocolDocument>(output.Document);
        Assert.Equal("Перевірка K (стать і рік народження)", doc.Title);   // no title of its own — the report's name
        Assert.Equal(["№", "Команда / учасник", "Рік", "Стать", "K", "Проблема"], doc.ColumnHeaders);
        Assert.Equal("06.06.2026", doc.DateText);
        Assert.Empty(doc.Officials);                                     // the report asks for none
        Assert.NotNull(doc.Footer);

        // «Лише команди з проблемами» (default): the team with a problem, a caption row over its legs.
        var section = Assert.Single(doc.Sections);
        Assert.Equal("W", section.GroupName);
        Assert.Equal(3, section.Rows.Count);
        Assert.True(section.Rows[0].IsTeamHeader);
        Assert.Equal(["602", "Missing", "", "", "", ""], section.Rows[0].Cells);
        Assert.True(section.Rows[1].IsSubRow);
        Assert.Equal("немає року народження", section.Rows[1].Cells[5]);
        Assert.Equal("не вказано стать", section.Rows[2].Cells[5]);
        Assert.NotEmpty(Sp.GetRequiredService<IResultProtocolWriter>().Write(doc));

        // The report's setting, saved for the competition: every team.
        await Editor.SavePluginReportSettingsAsync("weighted.check", c.Day(1).Id,
            new Dictionary<string, object?> { ["onlyProblems"] = false });
        var settings = await Editor.GetPluginReportSettingsAsync("weighted.check", c.Day(1).Id);
        Assert.Equal(false, settings!.Values["onlyProblems"]);
        var all = await Editor.BuildPluginReportAsync("weighted.check", c.Day(1).Id, Labels());
        Assert.Equal(9, all.Document!.Sections.Single().Rows.Count);
        Assert.Equal(["1", "Man", "1990", "Ч", "0.975", ""], all.Document.Sections.Single().Rows[1].Cells);   // 36 years in 2026 → «35–39»
        Assert.Equal(["2", "Odd", "1990", "Ч", "0.975", ""], all.Document.Sections.Single().Rows[2].Cells);
        Assert.Equal(["2", "Fine2", "1990", "Ж", "0.860", ""], all.Document.Sections.Single().Rows[8].Cells);

        // K comes from the competition's own coefficient table, not the default one.
        await Editor.SaveDisciplineSettingsAsync(c.Day(1).Id, new DisciplineId("weighted.relay"),
            new Dictionary<string, object?>
            {
                ["k"] = new TableValue([new Dictionary<string, string?> { ["range"] = "0–99", ["Ч"] = "0.5", ["Ж"] = "0.4" }])
            });
        var edited = await Editor.BuildPluginReportAsync("weighted.check", c.Day(1).Id, Labels());
        Assert.Equal("0.500", edited.Document!.Sections.Single().Rows[1].Cells[4]);
        Assert.Equal("0.400", edited.Document.Sections.Single().Rows[8].Cells[4]);

        // Everyone fixed: no sections, the «all good» line.
        await Editor.SavePluginReportSettingsAsync("weighted.check", c.Day(1).Id,
            new Dictionary<string, object?> { ["onlyProblems"] = true });
        await Editor.SetParticipantFieldAsync(odd.Id, "gender", "ж");
        await Editor.SetParticipantFieldAsync((await c.GetLinkAsync("NoGender", 1)).ParticipantId, "gender", "Ч");
        var store = Sp.GetRequiredService<IEventStore>();
        var p = (await store.GetParticipantsAsync(c.Folder)).Single(x => x.FullName == "NoYear");
        p.BirthDate = born;
        await store.UpdateParticipantAsync(c.Folder, p);
        var good = await Editor.BuildPluginReportAsync("weighted.check", c.Day(1).Id, Labels());
        Assert.Empty(good.Document!.Sections);
        Assert.Equal("У всіх учасників є рік народження і стать «Ч» або «Ж».", good.Document.FilterSummary);
    }
}
