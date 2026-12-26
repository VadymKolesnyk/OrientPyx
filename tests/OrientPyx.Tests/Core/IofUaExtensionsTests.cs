using System.Text;
using System.Xml.Linq;
using System.Xml.Schema;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The program's own part of an IOF file (<see cref="IofExtensions"/>, «ua:») and the EntryList export: on by default,
/// valid against IOF.xsd, and read back into another competition — a person entered
/// differently on two days as one participant.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class IofUaExtensionsTests
{
    private static readonly XNamespace Ns = IofDataStandard.Namespace;
    private static readonly XNamespace Ua = IofExtensions.Namespace;

    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();
    private static TimeSpan T(int h, int m) => new(h, m, 0);

    private static async Task<string> ExportAsync(CompetitionBuilder c, IofListKind kind, bool? extensions, params int[] days)
    {
        var bytes = await Sp.GetRequiredService<IIofExportService>().BuildAsync(
            new IofExportRequest(kind, days.Select(d => c.Day(d).Id).ToList(), "День") { Extensions = extensions });
        Checks.IsIofXml(bytes);
        var text = Encoding.UTF8.GetString(bytes);
        IsPublishedUa(XDocument.Parse(text));
        return text;
    }

    // Every «ua:» element is one of the published schema (website/content/iof/ua/1.xsd) with a value of its type.
    private static void IsPublishedUa(XDocument doc)
    {
        var schemas = new XmlSchemaSet();
        schemas.Add(null, Path.Combine(TestEnvironment.RepoRoot, "website", "content", "iof", "ua", "1.xsd"));
        schemas.Compile();
        var errors = new List<string>();
        foreach (var element in doc.Descendants().Where(e => e.Name.Namespace == Ua))
        {
            Assert.True(schemas.GlobalElements.Contains(new System.Xml.XmlQualifiedName(element.Name.LocalName, Ua.NamespaceName)),
                $"ua:{element.Name.LocalName} is not in 1.xsd");
            new XDocument(new XElement(element)).Validate(schemas, (_, e) => errors.Add(e.Message));
        }
        Assert.Empty(errors);
    }

    // Two days. Іваненко: every detail, another group and chip on day 2. Петренко: the same on both days.
    private static async Task<CompetitionBuilder> SourceAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofua"), dayCount: 2, name: "Заявки");
        var club = new Club { Name = "Азимут" };
        await Store.AddClubAsync(c.Folder, club);
        var region = new Region { Name = "Київська" };
        await Store.AddRegionAsync(c.Folder, region);
        var school = new Dussh { Name = "ДЮСШ №1" };
        await Store.AddDusshAsync(c.Folder, school);
        await c.AddGroupAsync("Ч21", "31");
        await c.AddGroupAsync("Ч35", "31");
        await c.AddRunnerAsync("Іваненко Петро", "1", "101", "Ч21", T(10, 5), p =>
        {
            p.ClubId = club.Id;
            p.RegionId = region.Id;
            p.DusshId = school.Id;
            p.Rank = "КМС";
            p.Coach = "Коваль О. & син";
            p.Representative = "Мороз Г.";
            p.SportsSociety = "О";
            p.IsFsouMember = true;
            p.ScoringTeamNumber = 2;
            p.BirthDate = new DateTimeOffset(1990, 5, 6, 0, 0, 0, TimeSpan.Zero);
            p.Payment = "150";
        });
        await c.AddRunnerAsync("Петренко Олег", "2", "102", "Ч21", T(10, 6), p => p.RegionId = region.Id);
        var groups = await Store.GetGroupsAsync(c.Folder);
        await c.UpdateLinkAsync("Іваненко Петро", 2, l => { l.GroupId = groups.Single(g => g.Name == "Ч35").Id; l.Chip = "555"; });
        await c.SelectAsync();
        var email = await Editor.AddCustomFieldAsync("Пошта", CustomFieldKind.Text, []);
        var size = await Editor.AddCustomFieldAsync("Розмір", CustomFieldKind.Choice, [new ChoiceOption("M"), new ChoiceOption("L")]);
        var id = (await Store.GetParticipantsAsync(c.Folder)).Single(p => p.FullName == "Іваненко Петро").Id;
        await Editor.SetParticipantFieldAsync(id, email!.Key, "a@b.c");
        await Editor.SetParticipantFieldAsync(id, size!.Key, "L");
        return c;
    }

    [Theory]
    [InlineData(IofListKind.StartList)]
    [InlineData(IofListKind.ResultList)]
    public async Task ResultsAndStarts_CarryTheDataUnlessSwitchedOff(IofListKind kind)
    {
        var c = await SourceAsync();
        // A caller that does not say (auto-export, API, assistant) takes the saved setting — on when nothing is saved.
        Assert.Contains("<ua:Coach>", await ExportAsync(c, kind, null, 1));
        await Editor.SaveIofExportSettingsAsync(new IofExportSettings { Extensions = false });
        var plain = await ExportAsync(c, kind, null, 1);
        Assert.DoesNotContain("Extensions", plain);
        Assert.DoesNotContain("xmlns:ua", plain);

        var doc = XDocument.Parse(await ExportAsync(c, kind, true, 1));
        Assert.Equal(IofExtensions.Namespace, doc.Root!.Attribute(XNamespace.Xmlns + "ua")?.Value);
        var person = doc.Descendants(Ns + "Person").Single(p => p.Value.Contains("Іваненко"));
        var own = person.Element(Ns + "Extensions")!.Elements().ToList();
        Assert.Equal(
            ["Region", "SportsSchool", "Rank", "Coach", "Representative", "SportsSociety", "FsouMember", "ScoringTeamNumber", "Field", "Field"],
            own.Select(e => e.Name.LocalName));
        Assert.All(own, e => Assert.Equal(Ua, e.Name.Namespace));
        // The only affiliation is the Organisation: nothing is left for the extensions.
        var other = doc.Descendants(Ns + "Person").Single(p => p.Value.Contains("Петренко"));
        Assert.Null(other.Element(Ns + "Extensions"));
    }

    [Fact]
    public async Task HiddenFields_AreLeftOutOfEveryFile()
    {
        var c = await SourceAsync();
        var email = (await Editor.GetCustomFieldsAsync()).Single(f => f.Label == "Пошта").Key;
        await Editor.SaveIofExportSettingsAsync(new IofExportSettings
        {
            HiddenFields = [IofExtensions.Region, IofExtensions.Coach, IofExtensions.FsouMember, IofExtensions.FieldChoice(email)]
        });
        foreach (var kind in Enum.GetValues<IofListKind>())
        {
            var person = XDocument.Parse(await ExportAsync(c, kind, null, 1)).Descendants(Ns + "Person").First(p => p.Value.Contains("Іваненко"));
            Assert.Equal(["SportsSchool", "Rank", "Representative", "SportsSociety", "ScoringTeamNumber", "Field"],
                person.Element(Ns + "Extensions")!.Elements().Select(e => e.Name.LocalName));
            Assert.DoesNotContain("a@b.c", person.Value);
        }
    }

    [Fact]
    public async Task HiddenResultFields_AreLeftOut()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofua6"), name: "Віднятий час 2");
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1", s => s.NeutralLegs = "31>32");
        await c.AddRunnerAsync("Іваненко Петро", "1", "101", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "101", "31 32", T(10, 0), T(10, 30));
        await c.SelectAsync();
        await Editor.SaveIofExportSettingsAsync(new IofExportSettings { HiddenFields = [.. IofExtensions.ResultChoices] });
        Assert.DoesNotContain("<ua:", await ExportAsync(c, IofListKind.ResultList, null, 1));
    }

    [Fact]
    public async Task EntryList_ReadsBackIntoAnotherCompetition()
    {
        var c = await SourceAsync();
        var xml = await ExportAsync(c, IofListKind.EntryList, null, 1, 2);
        var entries = XDocument.Parse(xml).Descendants(Ns + "PersonEntry").ToList();
        Assert.Equal(3, entries.Count); // Іваненко twice (another group), Петренко once with both days
        Assert.Single(entries, e => e.Elements(Ns + "RaceNumber").Count() == 2);
        Assert.Single(entries, e => e.Element(Ns + "AssignedFee") is not null); // one payment for the competition

        var data = new UofXmlParser().Parse(xml);
        var target = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofua2"), dayCount: 2);
        await target.SelectAsync();
        var fields = await Editor.GetImportFileFieldsAsync(data);
        Assert.Equal(["Пошта", "Розмір"], fields.Select(f => f.Label));
        Assert.All(fields, f => Assert.False(f.Exists));
        await Editor.ImportParticipantsAsync(
            data with { FileFieldKeys = fields.Select(f => f.Key).ToList() }, clearFirst: false, ParticipantImportScope.AllDays);

        var roster = await Editor.GetParticipantRosterAsync();
        Assert.Equal(2, roster.Count);
        var row = roster.Single(r => r.FullName == "Іваненко Петро");
        Assert.Equal(("Азимут", "Київська", "ДЮСШ №1"), (row.ClubName, row.RegionName, row.DusshName));
        Assert.Equal(("КМС", "Коваль О. & син", "Мороз Г.", true, "150"),
            (row.Rank, row.Coach, row.Representative, row.IsFsouMember, row.Payment));
        Assert.Equal([("Ч21", "101"), ("Ч35", "555")], row.Days.OrderBy(d => d.DayNumber).Select(d => (d.GroupName, d.Chip)));
        var stored = (await Store.GetParticipantsAsync(target.Folder)).Single(p => p.Id == row.ParticipantId);
        Assert.Equal(("О", 2), (stored.SportsSociety, stored.ScoringTeamNumber));
        var created = (await Editor.GetCustomFieldsAsync()).Where(f => !f.IsSystem).ToList();
        Assert.Equal([CustomFieldKind.Text, CustomFieldKind.Choice], created.Select(f => f.Kind));
        Assert.Equal(["a@b.c", "L"], created.Select(f => row.Fields[f.Key]));

        // Again: nobody is added, both entries update the one participant (the file has no codes).
        var preview = await Editor.PreviewParticipantImportAsync(data, ParticipantImportScope.AllDays);
        Assert.DoesNotContain(preview.Added, a => a.FullName == "Іваненко Петро");
        await Editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Single(await Editor.GetParticipantRosterAsync(), r => r.FullName == "Іваненко Петро");
    }

    [Fact]
    public async Task EntryList_IntoOneDay_TakesThatDaysEntry()
    {
        var c = await SourceAsync();
        var data = new UofXmlParser().Parse(await ExportAsync(c, IofListKind.EntryList, null, 1, 2));
        var target = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofua3"), dayCount: 2);
        await target.SelectAsync();
        await Editor.ImportParticipantsAsync(data, clearFirst: false,
            ParticipantImportScope.CurrentDay(1, ParticipantLinkField.FullName));
        var row = (await Editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Іваненко Петро");
        var day = row.Days.Single(d => d.DayNumber == 1);
        Assert.Equal(("Ч21", "101"), (day.GroupName, day.Chip));
    }

    [Fact]
    public async Task EntryList_RegionAsOrganisation_TheClubGoesToTheExtensions()
    {
        var c = await SourceAsync();
        await Editor.SaveIofExportSettingsAsync(new IofExportSettings { Organisation = IofOrganisationSource.Region });
        var xml = await ExportAsync(c, IofListKind.EntryList, null, 1);
        Assert.Contains("<ua:Club>Азимут</ua:Club>", xml);
        Assert.DoesNotContain("ua:Region", xml);
        var runner = new UofXmlParser().Parse(xml).Participants.Single(p => p.FullName == "Іваненко Петро");
        Assert.Equal(("Азимут", "Київська"), (runner.Club, runner.Region));
    }

    [Fact]
    public async Task EntryList_TeamsReadBackAsTheirKind()
    {
        var c = await IofXmlExportTests.BuildAsync();
        var data = new UofXmlParser().Parse(await ExportAsync(c, IofListKind.EntryList, null, 1));
        var patrol = data.Participants.Where(p => p.Team == "Сокіл").ToList();
        Assert.Equal(2, patrol.Count);
        Assert.All(patrol, p => Assert.Equal((false, null, ""), (p.RelayOnImportedDays, p.RelayLeg, p.RelayTeamName)));
        var relay = data.Participants.Where(p => p.RelayTeamName == "Вітер").ToList();
        Assert.Equal([1, 2], relay.Select(p => p.RelayLeg));

        var target = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofua4"));
        await target.AddGroupAsync("Рогейн", "31 32 33 34", s => s.DisciplineOverride = DisciplineId.Rogaine);
        await target.SelectAsync();
        await Editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        var teams = await Store.GetTeamsAsync(target.Folder, target.Day(1).Id);
        Assert.Equal(["Вітер", "Сокіл", "Хвиля"], teams.Select(t => t.Name).Order(StringComparer.CurrentCulture));
    }

    [Fact]
    public async Task ResultList_NeutralTimeIsWritten()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofua5"), name: "Віднятий час");
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1", s => s.NeutralLegs = "31>32");
        await c.AddRunnerAsync("Іваненко Петро", "1", "101", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "101", "31 32", T(10, 0), T(10, 30));
        await c.SelectAsync();
        var result = XDocument.Parse(await ExportAsync(c, IofListKind.ResultList, true, 1)).Descendants(Ns + "Result").Single();
        var neutral = int.Parse(result.Element(Ns + "Extensions")!.Element(Ua + "NeutralTime")!.Value);
        Assert.Equal(30 * 60, neutral + int.Parse(result.Element(Ns + "Time")!.Value));
    }

    [Fact]
    public void RepeatedRows_OnlyDisjointDaysOfOnePerson()
    {
        static UofParticipant Row(string name, int[] days, string code = "", int? year = 1990) => new()
        {
            FullName = name, DayNumbers = days, FsouCode = code,
            BirthDate = year is { } y ? new DateTimeOffset(y, 1, 1, 0, 0, 0, TimeSpan.Zero) : null
        };
        var rows = new[]
        {
            Row("Іваненко Петро", [1]), Row("Іваненко Петро", [2]),              // one person
            Row("Іваненко Петро", [1, 2], year: 2005),                            // a namesake
            Row("Коваль Олег", [1]), Row("Коваль Олег", [1]),                     // the same day twice
            Row("Мороз Ганна", []), Row("Мороз Ганна", [2]),                      // no days given
            Row("Ткач Лев", [1], "7"), Row("Ткач Л.", [2], "7"),                  // one code
            Row("Бондар Ян", [1], "8"), Row("Бондар Ян", [2], "9"),               // two codes
        };
        Assert.Equal([(1, 0), (8, 7)], ImportPersonMatch.RepeatedRows(rows).Select(r => (r.Key, r.Value)).Order());
    }
}
