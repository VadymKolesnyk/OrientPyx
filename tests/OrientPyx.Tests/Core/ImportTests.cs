using OrientPyx.BusinessLogic.Services.Text;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Presentation.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>Participant and course imports: the CSV parser, IOF XML 3.0 course data and entry lists, UOF XML,
/// and the service methods that apply them to a competition.</summary>
[Collection(AppCollection.Name)]
public sealed class ImportTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private const string IofCourses = """
        <?xml version="1.0" encoding="UTF-8"?>
        <CourseData xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
          <Event><Name>Test</Name></Event>
          <RaceCourseData>
            <Map><Scale>10000</Scale></Map>
            <Control><Id>S1</Id><Position lng="30.500" lat="50.450"/><MapPosition x="0" y="0" unit="mm"/></Control>
            <Control><Id>31</Id><Position lng="30.501" lat="50.450"/><MapPosition x="10" y="0" unit="mm"/></Control>
            <Control><Id>32</Id><Position lng="30.501" lat="50.451"/><MapPosition x="10" y="10" unit="mm"/></Control>
            <Control><Id>F1</Id><Position lng="30.500" lat="50.451"/><MapPosition x="0" y="10" unit="mm"/></Control>
            <Course><Name>Ч18</Name><Length>400</Length><Climb>10</Climb>
              <CourseControl type="Start"><Control>S1</Control></CourseControl>
              <CourseControl type="Control"><Control>31</Control></CourseControl>
              <CourseControl type="Control"><Control>32</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl>
            </Course>
            <Course><Name>Ж16_A</Name><CourseFamily>Ж16</CourseFamily><Length>500</Length>
              <CourseControl type="Start"><Control>S1</Control></CourseControl>
              <CourseControl type="Control"><Control>31</Control></CourseControl>
              <CourseControl type="Control"><Control>32</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl>
            </Course>
            <Course><Name>Ж16_B</Name><CourseFamily>Ж16</CourseFamily><Length>520</Length>
              <CourseControl type="Start"><Control>S1</Control></CourseControl>
              <CourseControl type="Control"><Control>32</Control></CourseControl>
              <CourseControl type="Control"><Control>31</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl>
            </Course>
          </RaceCourseData>
        </CourseData>
        """;

    // <BibNumber> in a <TeamEntry> is off-schema (IOF 3.0 has none there; some programs write it anyway): the reader
    // still takes it as the team number, but a schema-valid EntryList brings its teams without numbers.
    private const string IofEntries = """
        <?xml version="1.0" encoding="UTF-8"?>
        <EntryList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
          <Event><Name>Test</Name></Event>
          <TeamEntry>
            <BibNumber>7</BibNumber><Name>Team A</Name>
            <Organisation><Name>Клуб А</Name></Organisation>
            <TeamEntryPerson><Person><Name><Family>Коваль</Family><Given>Олег</Given></Name></Person><Leg>1</Leg><ControlCard>8002001</ControlCard></TeamEntryPerson>
            <TeamEntryPerson><Person><Name><Family>Бондар</Family><Given>Ігор</Given></Name></Person><Leg>2</Leg><ControlCard>8002002</ControlCard></TeamEntryPerson>
            <Class><Name>Ч21Е</Name></Class>
          </TeamEntry>
          <PersonEntry>
            <Person><Name><Family>Петренко</Family><Given>Іван</Given></Name><BirthDate>2008-03-05</BirthDate></Person>
            <Organisation><Name>Клуб А</Name></Organisation>
            <ControlCard>8001234</ControlCard>
            <Class><Name>Ч18</Name></Class>
          </PersonEntry>
          <PersonEntry>
            <Person><Name><Family>Шевченко</Family><Given>Марія</Given></Name><BirthDate>2009-07-01</BirthDate></Person>
            <ControlCard>0</ControlCard>
            <Class><Name>Ж16</Name></Class>
          </PersonEntry>
        </EntryList>
        """;

    private const string Uof = """
        <?xml version="1.0" encoding="windows-1251"?>
        <UOFData>
          <Orgs>ФСОУ</Orgs>
          <Sportsman><FIO>Петренко Іван</FIO><Predst>Київ</Predst><FOUCode>12345</FOUCode><FSOU>1</FSOU>
            <Birthday>05.03.2008</Birthday><Qualification>КМС</Qualification><PAY>200</PAY>
            <Trener>Коваль О.</Trener><Trener>Бондар І.</Trener><Region>Київ</Region><Club>Клуб А</Club>
            <DUSSH>ДЮСШ 1</DUSSH><Group>Ч18</Group><Chip>8001234</Chip><ProgEvent>1,2</ProgEvent></Sportsman>
          <Sportsman><FIO>Шевченко Марія</FIO><FOUCode>12346</FOUCode><FSOU>0</FSOU><Birthday>01.07.2009</Birthday>
            <Region>Львів</Region><Group>Ж16</Group><Chip>0</Chip><ProgEvent>1</ProgEvent></Sportsman>
        </UOFData>
        """;

    [Fact]
    public void CsvParser_DetectsSeparatorHandlesQuotesAndPadsRows()
    {
        var parser = new CsvParser();
        var semi = parser.Parse("ПІБ;Номер;Група\n\"Коваль, Олег\";12;Ч21\nБондар Ігор;13\n\n");
        Assert.Equal(["ПІБ", "Номер", "Група"], semi.Header);
        Assert.Equal(2, semi.Rows.Count);
        Assert.Equal(["Коваль, Олег", "12", "Ч21"], semi.Rows[0]);
        Assert.Equal(["Бондар Ігор", "13", ""], semi.Rows[1]);

        var comma = parser.Parse("name,club\n\"He said \"\"hi\"\"\",X\n");
        Assert.Equal(["He said \"hi\"", "X"], comma.Rows[0]);
    }

    [Fact]
    public void ImportTarget_KeysAreStable()
    {
        Assert.Equal("field.gender", ImportTarget.Field("gender").Key);
        Assert.Equal("gender", ImportTarget.Field("gender").FieldKey);
        Assert.Contains(ImportTarget.Builtins, t => t.Key == "FullName");
        Assert.True(new ImportTarget("Chip").IsBuiltin);
        Assert.Equal("relay.leg", ImportTarget.RelayLeg.Key);
    }

    [Fact]
    public void IofXml_ParsesControlsCoursesAndVariantFamilies()
    {
        var data = new IofXmlParser().Parse(IofCourses);
        Assert.Equal("3.0", data.Version);
        Assert.Equal(10000, data.MapScale);
        Assert.Equal(4, data.Controls.Count);
        Assert.Equal(ControlPointType.Start, data.Controls.Single(x => x.Code == "S1").Type);
        Assert.Equal(ControlPointType.Finish, data.Controls.Single(x => x.Code == "F1").Type);
        Assert.Equal(ControlPointType.Regular, data.Controls.Single(x => x.Code == "31").Type);
        Assert.Equal(10, data.Controls.Single(x => x.Code == "31").MapX);

        Assert.Equal(["Ч18", "Ж16"], data.Courses.Select(x => x.Name));
        var plain = data.Courses[0];
        Assert.Equal(400, plain.Length);
        Assert.Empty(plain.Variants);
        var family = data.Courses[1];
        Assert.Equal(["A", "B"], family.Variants.Select(v => v.Code));
        Assert.Equal(["S1", "32", "31", "F1"], family.Variants[1].ControlCodes);
        Assert.Throws<IofXmlFormatException>(() => new IofXmlParser().Parse("<Nope/>"));
    }

    [Fact]
    public async Task IofXml_ImportsControlPointsAndGroups()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iof"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var data = new IofXmlParser().Parse(IofCourses);

        var points = await editor.ImportControlPointsAsync(data, replaceAll: true);
        Assert.Equal(4, points.Imported);
        Assert.True(points.Replaced);
        var stored = await editor.GetControlPointsAsync();
        Assert.Equal(4, stored.Count);
        Assert.Equal(ControlPointType.Start, stored.Single(p => p.Code == "S1").Type);

        var groups = await editor.ImportGroupsAsync(data, updateExisting: true);
        Assert.Equal(2, groups.Added);
        var rows = await editor.GetGroupDayRowsAsync();
        var ch18 = rows.Single(g => g.Name == "Ч18");
        Assert.Equal("S1 31 32 F1", ch18.CourseOrder);
        Assert.Equal(0.300m, ch18.DistanceKm);              // from map millimetres × scale, not the file's Length
        Assert.Equal(10, ch18.ClimbMeters);
        Assert.Null(ch18.DisciplineOverride);
        var zh16 = rows.Single(g => g.Name == "Ж16");
        Assert.Equal(DisciplineId.Scatter, zh16.DisciplineOverride);
        var variants = await editor.GetCourseVariantsAsync(zh16.GroupId);
        Assert.Equal(["A", "B"], variants.Select(v => v.Code));

        // A file without a climb (or with the 0 a program writes for «not entered») keeps the typed one.
        await editor.UpdateGroupDayRowAsync(ch18 with { ClimbMeters = 25 });
        foreach (var climb in new[] { "", "<Climb>0</Climb>" })
        {
            var without = new IofXmlParser().Parse(IofCourses.Replace("<Climb>10</Climb>", climb));
            await editor.ImportGroupsAsync(without, updateExisting: true);
            Assert.Equal(25, (await editor.GetGroupDayRowsAsync()).Single(g => g.Name == "Ч18").ClimbMeters);
        }

        // Re-importing with updateExisting=false leaves the groups alone; appending controls adds nothing new.
        var again = await editor.ImportGroupsAsync(data, updateExisting: false);
        Assert.Equal(0, again.Added);
        var appended = await editor.ImportControlPointsAsync(data, replaceAll: false);
        Assert.Equal(0, appended.Added);
    }

    [Fact]
    public async Task UofXml_ParsesAndImportsCreatingLookupsAndDays()
    {
        XmlEncodingReader.EnsureCodePagesRegistered();
        var bytes = Encoding.GetEncoding(1251).GetBytes(Uof);
        var xml = XmlEncodingReader.DecodeXml(bytes);
        var data = new UofXmlParser().Parse(xml);
        Assert.Equal("ФСОУ", data.Organisation);
        Assert.Equal(2, data.Participants.Count);
        var ivan = data.Participants[0];
        Assert.Equal("Петренко Іван", ivan.FullName);
        Assert.True(ivan.IsFsouMember);
        Assert.Equal("Коваль О., Бондар І.", ivan.Coach);
        Assert.Equal(new DateTime(2008, 3, 5), ivan.BirthDate!.Value.DateTime);
        Assert.Equal([1, 2], ivan.DayNumbers);
        Assert.Equal("", data.Participants[1].Chip);          // "0" means no chip

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("uof"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var result = await editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal(2, result.Added);
        Assert.Equal(0, result.Updated);
        Assert.Equal(1, result.DaysCreated);                   // ProgEvent 1,2 on a one-day competition

        var store = Sp.GetRequiredService<IEventStore>();
        Assert.Equal(2, (await store.GetDaysAsync(c.Folder)).Count);
        Assert.Equal(["Київ", "Львів"], (await editor.GetRegionsAsync()).Select(r => r.Name).OrderBy(x => x));
        Assert.Single(await editor.GetClubsAsync());
        Assert.Single(await editor.GetDusshesAsync());
        var roster = await editor.GetParticipantRosterAsync();
        Assert.Equal(2, roster.Count);
        var row = roster.Single(r => r.FullName == "Петренко Іван");
        Assert.Equal("Київ", row.RegionName);
        Assert.Equal("КМС", row.Rank);
        Assert.Equal(2, row.Days.Count(d => d.IsMember));
        Assert.Equal("8001234", row.Days[0].Chip);
        Assert.Equal("Ч18", row.Days[0].GroupName);

        // Second import of the same file updates by FSOU code instead of duplicating.
        var second = await editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal(0, second.Added);
        Assert.Equal(2, second.Updated);
        Assert.Equal(2, (await editor.GetParticipantRosterAsync()).Count);

        // Clear-first replaces everything.
        var third = await editor.ImportParticipantsAsync(data, clearFirst: true, ParticipantImportScope.AllDays);
        Assert.Equal(2, third.Added);
        Assert.Equal(2, (await editor.GetParticipantRosterAsync()).Count);
        Assert.Equal(2, (await editor.GetGroupsAsync()).Count);
    }

    [Fact]
    public async Task AllDays_PreviewListsAddedUpdatedMissing_AndReimportKeepsDeskChips()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("preview"));
        await c.AddGroupAsync("Ч21", "31");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();

        // First file: two athletes with FOU codes, one without a chip.
        UofParticipantData File(params UofParticipant[] rows) => new() { Participants = rows };
        UofParticipant Row(string name, string code, string group, string chip = "", string club = "", string number = "", string payment = "") =>
            new() { FullName = name, FsouCode = code, Group = group, Chip = chip, Club = club, Number = number, Payment = payment };
        await editor.ImportParticipantsAsync(File(
            Row("Петренко Іван", "1001", "Ч21", chip: "8001"),
            Row("Коваль Олег", "1002", "Ч21"),
            Row("Без Коду", "", "Ч21")), clearFirst: false, ParticipantImportScope.AllDays);

        // The desk hands Коваль a chip; the site's second export drops Петренко, adds a newcomer and moves Коваль's club.
        var koval = (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Коваль Олег");
        await editor.SetParticipantDayChipAsync(koval.ParticipantId, c.Day(1).Id, "7777");
        var second = File(
            Row("Коваль Олег", "1002", "Ч21", club: "Орієнтир"),
            Row("Новий Учасник", "1003", "Ч21"));

        var preview = await editor.PreviewParticipantImportAsync(second, ParticipantImportScope.AllDays);
        var added = Assert.Single(preview.Added);
        Assert.Equal("Новий Учасник", added.FullName);
        Assert.Equal(1, added.RowIndex);
        var updatedRow = Assert.Single(preview.Updated);
        Assert.Equal(koval.ParticipantId, updatedRow.ParticipantId);
        var change = Assert.Single(updatedRow.Changes);           // the club; the blank chip is not a change
        Assert.Equal(("Club", "", "Орієнтир"), (change.Field, change.Before, change.After));
        Assert.Equal(["Без Коду", "Петренко Іван"], preview.Missing.Select(m => m.FullName).OrderBy(x => x));
        Assert.Equal([1], preview.Missing.First().DayNumbers);
        Assert.Empty((await editor.PreviewParticipantImportAsync(second, ParticipantImportScope.CurrentDay(1, ParticipantLinkField.FsouCode))).Added);

        // Import leaving the newcomer out, then delete Петренко as the preview offered.
        var scope = ParticipantImportScope.AllDays.WithExcludedRows(new HashSet<int> { 1 });
        var result = await editor.ImportParticipantsAsync(second, clearFirst: false, scope);
        Assert.Equal(0, result.Added);
        Assert.Equal(1, result.Updated);
        var petrenko = preview.Missing.Single(m => m.FullName == "Петренко Іван");
        await editor.DeleteParticipantAsync(petrenko.ParticipantId);

        var roster = await editor.GetParticipantRosterAsync();
        Assert.Equal(["Без Коду", "Коваль Олег"], roster.Select(r => r.FullName).OrderBy(x => x));
        var kovalAfter = roster.Single(r => r.FullName == "Коваль Олег");
        Assert.Equal("7777", kovalAfter.Days[0].Chip);          // the desk chip survived the blank cell
        Assert.Equal("Орієнтир", kovalAfter.ClubName);

        // A "0" chip is "no chip" too; a real chip in the file does replace the stored one. The bib number follows
        // the same rule: "" / "0" keep the stored number, a real one replaces it.
        await editor.ImportParticipantsAsync(File(Row("Коваль Олег", "1002", "Ч21", chip: "0", number: "0")), clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal("7777", (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Коваль Олег").Days[0].Chip);
        await editor.ImportParticipantsAsync(File(Row("Коваль Олег", "1002", "Ч21", number: "15")), clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal("15", (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Коваль Олег").Number);
        await editor.ImportParticipantsAsync(File(Row("Коваль Олег", "1002", "Ч21", number: "0")), clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal("15", (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Коваль Олег").Number);
        var zeroPreview = await editor.PreviewParticipantImportAsync(File(Row("Коваль Олег", "1002", "Ч21", number: "0")), ParticipantImportScope.AllDays);
        Assert.DoesNotContain(zeroPreview.Updated.Single().Changes, ch => ch.Field == "Number");
        await editor.ImportParticipantsAsync(File(Row("Коваль Олег", "1002", "Ч21", chip: "9999")), clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal("9999", (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Коваль Олег").Days[0].Chip);

        // «Оплата»: the preview lists the change; with UpdatePayment off the desk's value survives the re-import
        // (an existing athlete), while a newcomer still gets the file's value; on, the file wins.
        await editor.ImportParticipantsAsync(File(Row("Коваль Олег", "1002", "Ч21", payment: "100")), clearFirst: false, ParticipantImportScope.AllDays);
        var paid = File(Row("Коваль Олег", "1002", "Ч21", payment: "250"), Row("Нова Платниця", "1004", "Ч21", payment: "50"));
        var paidPreview = await editor.PreviewParticipantImportAsync(paid, ParticipantImportScope.AllDays);
        Assert.Contains(paidPreview.Updated.Single().Changes, ch => ch.Field == "Payment" && ch.Before == "100" && ch.After == "250");
        await editor.ImportParticipantsAsync(paid, clearFirst: false, ParticipantImportScope.AllDays.WithUpdatePayment(false));
        var afterKeep = await editor.GetParticipantRosterAsync();
        Assert.Equal("100", afterKeep.Single(r => r.FullName == "Коваль Олег").Payment);
        Assert.Equal("50", afterKeep.Single(r => r.FullName == "Нова Платниця").Payment);
        await editor.ImportParticipantsAsync(paid, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal("250", (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Коваль Олег").Payment);
    }

    [Fact]
    public async Task UofXml_CurrentDayOnlyScopeLinksByNameAndNeverCreatesDays()
    {
        var data = new UofXmlParser().Parse(Uof);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("uofd"));
        await c.AddGroupAsync("Ч18", "31");
        await c.AddRunnerAsync("Петренко Іван", "7", "", "Ч18", configure: p => p.Rank = "I");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();

        var scope = ParticipantImportScope.CurrentDay(1, ParticipantLinkField.FullName, ParticipantUpdateFields.Rank);
        var result = await editor.ImportParticipantsAsync(data, clearFirst: false, scope);
        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.DaysCreated);
        Assert.Single(await Sp.GetRequiredService<IEventStore>().GetDaysAsync(c.Folder));
        var roster = await editor.GetParticipantRosterAsync();
        var ivan = roster.Single(r => r.FullName == "Петренко Іван");
        Assert.Equal("КМС", ivan.Rank);                        // the one field allowed to update
        Assert.Equal("7", ivan.Number);                        // the number was not in UpdateFields
        Assert.Equal("8001234", ivan.Days[0].Chip);            // the day link is always written
    }

    [Fact]
    public async Task IofEntryList_ReadsPersonsAndTeamsAndImportsRelayLegs()
    {
        var data = new UofXmlParser().Parse(IofEntries);
        Assert.Equal(4, data.Participants.Count);
        var member = data.Participants[0];                     // team members first
        Assert.Equal("Коваль Олег", member.FullName);
        Assert.Equal(7, member.RelayTeamNumber);
        Assert.Equal("Team A", member.RelayTeamName);
        Assert.Equal(1, member.RelayLeg);
        Assert.Equal("Клуб А", member.Club);                   // the team's organisation
        Assert.Equal("Ч21Е", member.Group);
        var person = data.Participants[2];
        Assert.Equal("Петренко Іван", person.FullName);
        Assert.Equal(new DateTime(2008, 3, 5), person.BirthDate!.Value.DateTime);
        Assert.Equal("", data.Participants[3].Chip);

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofe"), discipline: DisciplineId.Relay);
        await c.AddGroupAsync("Ч21Е", "31", s => s.LegCount = 2);
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var result = await editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal(4, result.Added);

        var teams = await editor.GetTeamsDataAsync();
        var team = Assert.Single(teams.Teams, t => t.GroupId == c.Groups["Ч21Е"].Id);
        Assert.Equal(7, team.Number);
        Assert.Equal("Team A", team.Name);
        Assert.Equal("Коваль Олег", team.Legs.Single(l => l.Leg == 1).FullName);
        Assert.Equal("Бондар Ігор", team.Legs.Single(l => l.Leg == 2).FullName);
    }

    private const string IofNs = "xmlns=\"http://www.orienteering.org/datastandard/3.0\" iofVersion=\"3.0\"";

    [Fact]
    public void IofEntryList_RaceNumbersBecomeDays_TeamMembersInheritTheTeamsDays()
    {
        var data = new UofXmlParser().Parse($"""
            <EntryList {IofNs}>
              <PersonEntry><Person><Name><Family>А</Family><Given>Один</Given></Name></Person><RaceNumber>2</RaceNumber><RaceNumber>1</RaceNumber><RaceNumber>2</RaceNumber><RaceNumber>0</RaceNumber><Class><Name>Ч18</Name></Class></PersonEntry>
              <PersonEntry><Person><Name><Family>Б</Family><Given>Два</Given></Name></Person><Class><Name>Ч18</Name></Class></PersonEntry>
              <TeamEntry><BibNumber>5</BibNumber><Name>T</Name><Race>2</Race><Class><Name>Е</Name></Class>
                <TeamEntryPerson><Person><Name><Family>В</Family><Given>Три</Given></Name></Person><Leg>1</Leg></TeamEntryPerson></TeamEntry>
            </EntryList>
            """);
        Assert.Equal([2], data.Participants[0].DayNumbers);               // team member first
        Assert.Equal([1, 2], data.Participants[1].DayNumbers);
        Assert.Empty(data.Participants[2].DayNumbers);
        Assert.Empty(data.Participants[0].RelayDayNumbers);
    }

    [Fact]
    public void IofEntryList_PersonIdOrganisationCardAndBirthDateRules()
    {
        var data = new UofXmlParser().Parse($"""
            <EntryList {IofNs}>
              <PersonEntry><Person><Id type="Eventor">E1</Id><Id type="FSOU">F100</Id><Name><Family>А</Family><Given>Один</Given></Name><BirthDate>2005-03-14+05:00</BirthDate></Person>
                <Organisation type="NationalRegion"><Name>Київ</Name></Organisation>
                <ControlCard punchingSystem="Emit">111</ControlCard><ControlCard punchingSystem="SI">222</ControlCard><Class><Name>Ч</Name></Class></PersonEntry>
              <PersonEntry><Person><Id>U7</Id><Name><Family>Б</Family><Given>Два</Given></Name></Person>
                <Organisation type="Club"><Name>Клуб</Name></Organisation>
                <ControlCard punchingSystem="Emit">333</ControlCard><ControlCard>444</ControlCard><Class><Name>Ч</Name></Class></PersonEntry>
              <PersonEntry><Person><Id>U8</Id><Id type="Eventor">E9</Id><Name><Family>В</Family><Given>Три</Given></Name></Person>
                <ControlCard punchingSystem="Emit">555</ControlCard><Class><Name>Ч</Name></Class></PersonEntry>
            </EntryList>
            """);
        var a = data.Participants[0];
        Assert.Equal("F100", a.FsouCode);
        Assert.Equal("E1", a.Raw["Id:Eventor"]);
        Assert.Equal("F100", a.Raw["Id:FSOU"]);
        Assert.Equal("Київ", a.Region);
        Assert.Equal("", a.Club);
        Assert.Equal("222", a.Chip);
        Assert.Equal(new DateTime(2005, 3, 14), a.BirthDate!.Value.DateTime);
        var b = data.Participants[1];
        Assert.Equal("U7", b.FsouCode);                                    // the only, untyped Id
        Assert.Equal("Клуб", b.Club);
        Assert.Equal("", b.Region);
        Assert.Equal("444", b.Chip);                                       // no punchingSystem
        var c = data.Participants[2];
        Assert.Equal("", c.FsouCode);                                      // several Ids, none FSOU
        Assert.Equal("U8", c.Raw["Id"]);
        Assert.Equal("555", c.Chip);                                       // the first
    }

    [Fact]
    public void IofEntryList_TeamWithoutBibStaysWithoutNumber_AndIsMatchedByName()
    {
        var data = new UofXmlParser().Parse($"""
            <EntryList {IofNs}>
              <TeamEntry><Id>1234567</Id><Name>Без номера</Name><Class><Name>Е</Name></Class>
                <TeamEntryPerson><Person><Name><Family>А</Family><Given>Один</Given></Name></Person><Leg>1</Leg></TeamEntryPerson></TeamEntry>
            </EntryList>
            """);
        var m = Assert.Single(data.Participants);
        Assert.Null(m.RelayTeamNumber);
        Assert.Equal("Без номера", m.RelayTeamName);
        Assert.True(m.RelayOnImportedDays);
        Assert.Equal("Е", m.RelayGroup);
    }

    private const string IofStarts = """
        <?xml version="1.0" encoding="UTF-8"?>
        <StartList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
          <Event><Name>Test</Name></Event>
          <ClassStart>
            <Class><Name>Ч18</Name></Class>
            <PersonStart>
              <Person><Id type="FSOU">F1</Id><Name><Family>Петренко</Family><Given>Іван</Given></Name><BirthDate>2008-03-05</BirthDate></Person>
              <Organisation><Name>Клуб А</Name></Organisation>
              <Start><BibNumber>11</BibNumber><StartTime>2026-06-01T10:05:30+03:00</StartTime><ControlCard>8001234</ControlCard></Start>
            </PersonStart>
          </ClassStart>
          <ClassStart>
            <Class><Name>Ч21Е</Name></Class>
            <TeamStart>
              <Name>Team A</Name><BibNumber>7</BibNumber>
              <Organisation><Name>Клуб Б</Name></Organisation>
              <TeamMemberStart><Person><Name><Family>Коваль</Family><Given>Олег</Given></Name></Person>
                <Start><BibNumber>7.1</BibNumber><Leg>1</Leg><StartTime>2026-06-01T11:00:00+03:00</StartTime><ControlCard>8002001</ControlCard></Start></TeamMemberStart>
              <TeamMemberStart><Person><Name><Family>Бондар</Family><Given>Ігор</Given></Name></Person>
                <Organisation><Name>Клуб В</Name></Organisation>
                <Start><BibNumber>7-2</BibNumber><ControlCard>8002002</ControlCard></Start></TeamMemberStart>
            </TeamStart>
          </ClassStart>
        </StartList>
        """;

    [Fact]
    public void IofStartList_ReadsStartsBibsLegsAndTeams()
    {
        var data = new UofXmlParser().Parse(IofStarts);
        Assert.Equal(3, data.Participants.Count);
        var p = data.Participants[0];
        Assert.Equal(("Петренко Іван", "Ч18", "11", "8001234", "F1"), (p.FullName, p.Group, p.Number, p.Chip, p.FsouCode));
        Assert.Equal(new TimeSpan(10, 5, 30), p.StartTime);
        var k = data.Participants[1];
        Assert.Equal((7, "Team A", 1, "Клуб Б"), (k.RelayTeamNumber, k.RelayTeamName, k.RelayLeg, k.Club));
        Assert.Equal(new TimeSpan(11, 0, 0), k.StartTime);
        var b = data.Participants[2];
        Assert.Equal((2, "Клуб В", (TimeSpan?)null), (b.RelayLeg, b.Club, b.StartTime));   // leg from the bib «7-2»
    }

    [Fact]
    public void IofStartList_MultipleStartsGiveDaysAndTheFirstOnesValues()
    {
        var data = new UofXmlParser().Parse($"""
            <StartList {IofNs}><ClassStart><Class><Name>Ч</Name></Class><PersonStart>
              <Person><Name><Family>А</Family><Given>Один</Given></Name></Person>
              <Start raceNumber="2"><StartTime>2026-06-02T09:00:00+03:00</StartTime></Start>
              <Start raceNumber="1"><StartTime>2026-06-01T10:00:00+03:00</StartTime></Start>
            </PersonStart></ClassStart></StartList>
            """);
        var p = Assert.Single(data.Participants);
        Assert.Equal([1, 2], p.DayNumbers);
        Assert.Equal(new TimeSpan(9, 0, 0), p.StartTime);
    }

    [Fact]
    public async Task IofStartList_RoundTripsIntoAnEmptyCompetition_AndStartFlagGuardsCurrentDayImport()
    {
        var data = new UofXmlParser().Parse(IofStarts);
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofs"), discipline: DisciplineId.Relay);
        await c.AddGroupAsync("Ч21Е", "31", s => s.LegCount = 2);
        await c.AddGroupAsync("Ч18", "31");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var result = await editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal(3, result.Added);

        var roster = await editor.GetParticipantRosterAsync();
        var ivan = roster.Single(r => r.FullName == "Петренко Іван");
        Assert.Equal(("F1", "11", "Клуб А"), (ivan.FsouCode, ivan.Number, ivan.ClubName));
        Assert.Equal(new DateTime(2008, 3, 5), ivan.BirthDate!.Value.DateTime);
        Assert.Equal("8001234", ivan.Days[0].Chip);
        Assert.Equal(new TimeSpan(10, 5, 30), ivan.Days[0].StartTime);
        Assert.Equal(new TimeSpan(11, 0, 0), roster.Single(r => r.FullName == "Коваль Олег").Days[0].StartTime);

        var team = Assert.Single((await editor.GetTeamsDataAsync()).Teams, t => t.GroupId == c.Groups["Ч21Е"].Id);
        Assert.Equal(7, team.Number);
        Assert.Equal("Team A", team.Name);
        Assert.Equal("Коваль Олег", team.Legs.Single(l => l.Leg == 1).FullName);
        Assert.Equal("Бондар Ігор", team.Legs.Single(l => l.Leg == 2).FullName);

        // «лише поточний день»: an existing link's start is rewritten only with the «Старт» flag; a null never clears.
        var later = new UofXmlParser().Parse(IofStarts.Replace("10:05:30", "12:00:00"));
        var keep = ParticipantImportScope.CurrentDay(1, ParticipantLinkField.FullName, ParticipantUpdateFields.None);
        await editor.ImportParticipantsAsync(later, clearFirst: false, keep);
        Assert.Equal(new TimeSpan(10, 5, 30),
            (await editor.GetParticipantRosterAsync()).Single(r => r.FullName == "Петренко Іван").Days[0].StartTime);
        var rewrite = ParticipantImportScope.CurrentDay(1, ParticipantLinkField.FullName, ParticipantUpdateFields.StartTime);
        await editor.ImportParticipantsAsync(later, clearFirst: false, rewrite);
        var after = await editor.GetParticipantRosterAsync();
        Assert.Equal(new TimeSpan(12, 0, 0), after.Single(r => r.FullName == "Петренко Іван").Days[0].StartTime);
        Assert.Equal(new TimeSpan(11, 0, 0), after.Single(r => r.FullName == "Коваль Олег").Days[0].StartTime);
        Assert.Null(after.Single(r => r.FullName == "Бондар Ігор").Days[0].StartTime);
    }
}
