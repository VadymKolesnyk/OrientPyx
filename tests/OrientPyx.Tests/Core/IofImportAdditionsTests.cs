using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// What the IOF 3.0 imports read besides persons and courses (snippets modelled on Eventor / MeOS files): the fee and the
/// paid amount (late fee → «Підвищений внесок», per race when the file pays per race), a chip per race, every contact /
/// the nationality / requested services as additional-field values, the <c>&lt;Event&gt;</c> header filling what the
/// competition has empty, a ResultList as a participant source, the classes of a course (ClassCourseAssignment,
/// AllowedOnLeg → «своя на кожен етап», 2.0.3 ClassShortName), a control's Score → «Бали», a ClassList's legs, and the
/// message naming the right page for another page's file.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class IofImportAdditionsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();
    private static TimeSpan T(int h, int m) => new(h, m, 0);

    private const string IofNs = "xmlns=\"http://www.orienteering.org/datastandard/3.0\" iofVersion=\"3.0\"";

    // ---- EntryList: fees, contacts, nationality, services, the event header

    private static readonly string EntryList = $"""
        <EntryList {IofNs}>
          <Event><Name>Кубок Дніпра</Name>
            <StartTime><Date>2026-06-12</Date></StartTime><EndTime><Date>2026-06-13</Date></EndTime>
            <Race><RaceNumber>1</RaceNumber><Name>Спринт</Name><StartTime><Date>2026-06-12</Date><Time>10:00:00+03:00</Time></StartTime></Race>
            <Race><RaceNumber>2</RaceNumber><Name>Середня</Name><StartTime><Date>2026-06-13</Date></StartTime></Race>
          </Event>
          <PersonEntry>
            <Person sex="F"><Id type="FSOU">7001</Id><Name><Family>Коваль</Family><Given>Олена</Given></Name>
              <Nationality code="UKR">Ukraine</Nationality>
              <Contact type="EmailAddress">olena@example.com</Contact><Contact type="PhoneNumber">+380441112233</Contact>
              <Contact type="MobilePhoneNumber">+380501112233</Contact><Contact type="EmailAddress">o.koval@example.org</Contact></Person>
            <Organisation><Name>Клуб А</Name></Organisation>
            <ControlCard punchingSystem="SI">8001234</ControlCard>
            <Class><Name>Ж21</Name></Class>
            <AssignedFee><Fee><Name>Стартовий внесок</Name><Amount currency="UAH">200</Amount></Fee><PaidAmount currency="UAH">200</PaidAmount></AssignedFee>
            <AssignedFee><Fee type="Late"><Name>Пізня заявка</Name><Amount currency="UAH">50.5</Amount></Fee><PaidAmount currency="UAH">50.5</PaidAmount></AssignedFee>
            <ServiceRequest><Service><Name>Прокат чипа</Name></Service><RequestedQuantity>1</RequestedQuantity></ServiceRequest>
            <ServiceRequest><Service><Name>Обід</Name></Service><RequestedQuantity>2</RequestedQuantity></ServiceRequest>
          </PersonEntry>
          <PersonEntry>
            <Person><Id type="FSOU">7002</Id><Name><Family>Бондар</Family><Given>Ігор</Given></Name></Person>
            <Class><Name>Ч21</Name></Class>
            <AssignedFee><Fee><Name>Стартовий внесок</Name><Amount currency="UAH">200</Amount><Percentage>50</Percentage></Fee><PaidAmount>0</PaidAmount></AssignedFee>
          </PersonEntry>
          <TeamEntry><Name>Дніпро 1</Name><Class><Name>Е</Name></Class>
            <TeamEntryPerson><Person><Name><Family>Шевченко</Family><Given>Марія</Given></Name></Person><Leg>1</Leg>
              <AssignedFee><Fee><Name>Етап</Name><Amount>100</Amount></Fee><PaidAmount>100</PaidAmount></AssignedFee></TeamEntryPerson>
            <TeamEntryPerson><Person><Name><Family>Мельник</Family><Given>Петро</Given></Name></Person><Leg>2</Leg></TeamEntryPerson>
            <AssignedFee><Fee type="Late"><Name>Пізня заявка команди</Name><Amount>60</Amount></Fee></AssignedFee>
          </TeamEntry>
        </EntryList>
        """;

    [Fact]
    public void EntryList_ReadsFeesContactsNationalityServicesAndTheEventHeader()
    {
        var data = new UofXmlParser().Parse(EntryList);
        Assert.Equal("EntryList", data.SourceKind);

        var olena = data.Participants.Single(p => p.FullName == "Коваль Олена");
        Assert.Equal("250.5", olena.Payment);                        // every PaidAmount, currency ignored
        Assert.True(olena.PaysRaisedFee);                            // a Fee type="Late"
        Assert.Equal("250.5", olena.Raw["Fee"]);
        Assert.Equal("olena@example.com, o.koval@example.org", olena.Raw["Contact:EmailAddress"]);
        Assert.Equal("+380441112233", olena.Raw["Contact:PhoneNumber"]);
        Assert.Equal("+380501112233", olena.Raw["Contact:MobilePhoneNumber"]);
        Assert.Equal("UKR", olena.Raw["Nationality"]);
        Assert.Equal("Ukraine", olena.Raw["Nationality:Name"]);
        Assert.Equal("1", olena.Raw["Service:Прокат чипа"]);
        Assert.Equal("2", olena.Raw["Service:Обід"]);

        var ihor = data.Participants.Single(p => p.FullName == "Бондар Ігор");
        Assert.Equal("", ihor.Payment);                              // PaidAmount 0 = nothing paid
        Assert.False(ihor.PaysRaisedFee);
        Assert.Equal("300", ihor.Raw["Fee"]);                        // 200 + 50 %

        var maria = data.Participants.Single(p => p.FullName == "Шевченко Марія");
        Assert.Equal("100", maria.Payment);                          // her own fee
        Assert.True(maria.PaysRaisedFee);                            // the team's late fee
        var petro = data.Participants.Single(p => p.FullName == "Мельник Петро");
        Assert.Equal("", petro.Payment);
        Assert.True(petro.PaysRaisedFee);

        var header = data.Event!;
        Assert.Equal("Кубок Дніпра", header.Name);
        Assert.Equal((new DateOnly(2026, 6, 12), new DateOnly(2026, 6, 13)), (header.StartDate, header.EndDate));
        Assert.Equal([(1, "Спринт", (DateOnly?)new DateOnly(2026, 6, 12)), (2, "Середня", new DateOnly(2026, 6, 13))],
            header.Races.Select(r => (r.Number, r.Name, r.Date)));
    }

    [Fact]
    public async Task EntryList_PaymentAndLateFeeLandOnTheParticipant_ABlankNeverClears()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("ioffee"));
        await c.AddGroupAsync("Ж21", "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("Бондар Ігор", "", "", "Ч21");
        var stored = (await Store.GetParticipantsAsync(c.Folder)).Single();
        stored.FsouCode = "7002";                                    // matched by the file's FSOU id
        stored.Payment = "150";
        await Store.UpdateParticipantAsync(c.Folder, stored);
        await Store.SetParticipantPaysRaisedFeeAsync(c.Folder, stored.Id, true);
        await c.SelectAsync();

        var data = new UofXmlParser().Parse(EntryList);
        await Editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);

        var people = (await Store.GetParticipantsAsync(c.Folder)).ToDictionary(p => p.FullName);
        Assert.Equal(("250.5", true), (people["Коваль Олена"].Payment, people["Коваль Олена"].PaysRaisedFee));
        Assert.Equal(("150", true), (people["Бондар Ігор"].Payment, people["Бондар Ігор"].PaysRaisedFee)); // nothing paid in the file
    }

    // ---- StartList / ResultList: a chip, a payment and a late fee per race

    private static readonly string StartList = $"""
        <StartList {IofNs}>
          <Event><Name>Два дні</Name></Event>
          <ClassStart><Class><Name>Ч21</Name></Class>
            <PersonStart><Person><Name><Family>Іваненко</Family><Given>Петро</Given></Name></Person>
              <Start raceNumber="1"><StartTime>2026-06-06T10:05:00+03:00</StartTime><ControlCard>8001001</ControlCard>
                <AssignedFee><Fee><Name>День 1</Name><Amount>100</Amount></Fee><PaidAmount>100</PaidAmount></AssignedFee></Start>
              <Start raceNumber="2"><StartTime>2026-06-07T11:20:00+03:00</StartTime><ControlCard>8002002</ControlCard>
                <AssignedFee><Fee type="Late"><Name>День 2</Name><Amount>150</Amount></Fee><PaidAmount>150</PaidAmount></AssignedFee></Start>
            </PersonStart>
          </ClassStart>
        </StartList>
        """;

    [Fact]
    public void StartList_GivesAChipPaymentAndLateFeePerRace()
    {
        var runner = Assert.Single(new UofXmlParser().Parse(StartList).Participants);
        Assert.Equal(("8001001", "8002002"), (runner.ChipOn(1), runner.ChipOn(2)));
        Assert.Equal(("100", "150", "250"), (runner.PaymentOn(1), runner.PaymentOn(2), runner.Payment));
        Assert.Equal((false, true), (runner.PaysRaisedFeeOn(1), runner.PaysRaisedFeeOn(2)));
    }

    [Fact]
    public async Task StartList_PerDayPayment_EachDayGetsItsChipPaymentAndLateFee()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofpd"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        await c.SelectAsync();
        await Editor.SetPaymentPerDayAsync(true);

        await Editor.ImportParticipantsAsync(new UofXmlParser().Parse(StartList), clearFirst: false, ParticipantImportScope.AllDays);

        var person = Assert.Single(await Store.GetParticipantsAsync(c.Folder));
        var day1 = (await Store.GetParticipantDaysAsync(c.Folder, c.Day(1).Id)).Single(l => l.ParticipantId == person.Id);
        var day2 = (await Store.GetParticipantDaysAsync(c.Folder, c.Day(2).Id)).Single(l => l.ParticipantId == person.Id);
        Assert.Equal(("8001001", "100", false, T(10, 5)), (day1.Chip, day1.Payment, day1.PaysRaisedFee, day1.StartTime!.Value));
        Assert.Equal(("8002002", "150", true, T(11, 20)), (day2.Chip, day2.Payment, day2.PaysRaisedFee, day2.StartTime!.Value));
    }

    [Fact]
    public async Task StartList_CompetitionPayment_TheTotalAndAnyLateFee_ChipsStillPerDay()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofpc"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        await c.SelectAsync();

        await Editor.ImportParticipantsAsync(new UofXmlParser().Parse(StartList), clearFirst: false, ParticipantImportScope.AllDays);

        var person = Assert.Single(await Store.GetParticipantsAsync(c.Folder));
        Assert.Equal(("250", true), (person.Payment, person.PaysRaisedFee));
        var chips = new List<string>();
        foreach (var day in c.Days)
            chips.Add((await Store.GetParticipantDaysAsync(c.Folder, day.Id)).Single(l => l.ParticipantId == person.Id).Chip);
        Assert.Equal(["8001001", "8002002"], chips);
    }

    [Fact]
    public async Task ResultList_IsReadAsParticipants_NeverTheirResults()
    {
        var xml = $"""
            <ResultList {IofNs} status="Complete">
              <Event><Name>Результати</Name></Event>
              <ClassResult><Class><Name>Ч21</Name></Class>
                <PersonResult><Person><Name><Family>Іваненко</Family><Given>Петро</Given></Name></Person>
                  <Organisation><Name>Клуб А</Name></Organisation>
                  <Result><BibNumber>17</BibNumber><StartTime>2026-06-06T10:05:00+03:00</StartTime><FinishTime>2026-06-06T10:40:00+03:00</FinishTime>
                    <Time>2100</Time><Position>1</Position><Status>OK</Status><ControlCard>8001001</ControlCard></Result>
                </PersonResult>
              </ClassResult>
              <ClassResult><Class><Name>Е</Name></Class>
                <TeamResult><Name>Дніпро</Name><BibNumber>5</BibNumber>
                  <TeamMemberResult><Person><Name><Family>Шевченко</Family><Given>Марія</Given></Name></Person>
                    <Result><Leg>2</Leg><Status>OK</Status><ControlCard>8003003</ControlCard></Result></TeamMemberResult>
                </TeamResult>
              </ClassResult>
            </ResultList>
            """;
        var data = new UofXmlParser().Parse(xml);
        Assert.Equal("ResultList", data.SourceKind);
        var runner = data.Participants.Single(p => p.FullName == "Іваненко Петро");
        Assert.Equal(("Ч21", "Клуб А", "17", "8001001", T(10, 5)), (runner.Group, runner.Club, runner.Number, runner.Chip, runner.StartTime!.Value));
        var member = data.Participants.Single(p => p.FullName == "Шевченко Марія");
        Assert.Equal((5, "Дніпро", 2, "8003003"), (member.RelayTeamNumber!.Value, member.RelayTeamName, member.RelayLeg!.Value, member.Chip));

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofrl"));
        await c.AddGroupAsync("Ч21", "31");
        await c.SelectAsync();
        await Editor.ImportParticipantsAsync(data with { Participants = [runner] }, clearFirst: false, ParticipantImportScope.AllDays);
        var person = Assert.Single(await Store.GetParticipantsAsync(c.Folder));
        Assert.Empty((await Store.GetFinishReadoutsAsync(c.Folder, c.Day(1).Id)));           // no result came in
        Assert.Equal("8001001", (await Store.GetParticipantDaysAsync(c.Folder, c.Day(1).Id)).Single(l => l.ParticipantId == person.Id).Chip);
    }

    // ---- Typed values → additional fields by name

    [Fact]
    public async Task ContactsAndServices_FillAdditionalFieldsNamedByTheirType()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofraw"));
        await c.AddGroupAsync("Ж21", "31");
        await c.SelectAsync();
        var email = await Editor.AddCustomFieldAsync("EmailAddress", CustomFieldKind.Text, []);
        var chip = await Editor.AddCustomFieldAsync("Прокат чипа", CustomFieldKind.Number, []);
        var nationality = await Editor.AddCustomFieldAsync("Nationality", CustomFieldKind.Text, []);
        Assert.NotNull(email);
        Assert.NotNull(chip);
        Assert.NotNull(nationality);

        var data = new UofXmlParser().Parse(EntryList);
        data = data with { Participants = data.Participants.Where(p => p.FullName == "Коваль Олена").ToList() };
        var offered = await Editor.GetImportFileFieldsAsync(data);
        Assert.Equal("Contact:EmailAddress", offered.Single(f => f.Key == email.Key).SourceName);
        Assert.Equal("Service:Прокат чипа", offered.Single(f => f.Key == chip.Key).SourceName);
        Assert.Equal("Nationality", offered.Single(f => f.Key == nationality.Key).SourceName);

        await Editor.ImportParticipantsAsync(data with { FileFieldKeys = [email.Key, chip.Key, nationality.Key] }, false,
            ParticipantImportScope.AllDays);
        var values = (await Store.GetParticipantFieldValuesAsync(c.Folder)).ToDictionary(v => v.Key, v => v.Value);
        Assert.Equal("olena@example.com, o.koval@example.org", values[email.Key]);
        Assert.Equal("1", values[chip.Key]);
        Assert.Equal("UKR", values[nationality.Key]);
    }

    // ---- The event header fills only what is empty

    [Fact]
    public async Task EventHeader_FillsTheEmptyDatesAndDays_NeverOverwrites()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofev"), dayCount: 2);
        await c.SelectAsync();
        var info = (await Editor.GetInfoAsync())!;
        info.StartDate = null;
        info.EndDate = null;
        await Editor.SaveInfoAsync(info);
        var day2 = c.Day(2);
        day2.Date = null;
        await Store.UpdateDayAsync(c.Folder, day2);
        var header = new UofXmlParser().Parse(EntryList).Event!;

        var preview = await Editor.FillFromIofEventAsync(header, apply: false);
        Assert.Null(preview.Name);                                                   // the competition has a name
        Assert.Equal((new DateOnly(2026, 6, 12), new DateOnly(2026, 6, 13)), (preview.StartDate!.Value, preview.EndDate!.Value));
        Assert.Equal([2], preview.DayDates.Select(d => d.DayNumber));                // day 1 has its date
        Assert.Equal(info.Name, (await Editor.GetInfoAsync())!.Name);                // the preview wrote nothing
        Assert.Null((await Editor.GetInfoAsync())!.StartDate);

        await Editor.FillFromIofEventAsync(header, apply: true);
        var after = (await Editor.GetInfoAsync())!;
        Assert.Equal(new DateTime(2026, 6, 12), after.StartDate!.Value.Date);
        Assert.Equal(new DateTime(2026, 6, 13), after.EndDate!.Value.Date);
        var days = (await Editor.GetDaysAsync()).ToDictionary(d => d.Number);
        Assert.Equal(new DateTime(2026, 6, 13), days[2].Date!.Value.Date);
        Assert.Equal(c.Day(1).Date, days[1].Date);
        Assert.True((await Editor.FillFromIofEventAsync(header, apply: false)).IsEmpty);   // nothing left to fill
    }

    // ---- CourseData: classes, legs, scores

    private static readonly string Courses = $"""
        <CourseData {IofNs}>
          <Event><Name>Тест</Name></Event>
          <RaceCourseData>
            <Control><Id>S1</Id></Control><Control><Id>31</Id></Control><Control><Id>32</Id></Control>
            <Control><Id>33</Id></Control><Control><Id>F1</Id></Control>
            <Course><Name>Long A</Name><Length>5200</Length>
              <CourseControl type="Start"><Control>S1</Control></CourseControl>
              <CourseControl><Control>31</Control><Score>10</Score></CourseControl><CourseControl><Control>32</Control><Score>20</Score></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl></Course>
            <Course><Name>Short</Name>
              <CourseControl type="Start"><Control>S1</Control></CourseControl><CourseControl><Control>33</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl></Course>
            <Course><Name>Е-1</Name><CourseFamily>Е</CourseFamily>
              <CourseControl type="Start"><Control>S1</Control></CourseControl><CourseControl><Control>31</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl></Course>
            <Course><Name>Е-2A</Name><CourseFamily>Е</CourseFamily>
              <CourseControl type="Start"><Control>S1</Control></CourseControl><CourseControl><Control>32</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl></Course>
            <Course><Name>Е-2B</Name><CourseFamily>Е</CourseFamily>
              <CourseControl type="Start"><Control>S1</Control></CourseControl><CourseControl><Control>33</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl></Course>
            <Course><Name>Без класу</Name>
              <CourseControl type="Start"><Control>S1</Control></CourseControl><CourseControl><Control>33</Control></CourseControl>
              <CourseControl type="Finish"><Control>F1</Control></CourseControl></Course>
            <ClassCourseAssignment><ClassName>Ч21</ClassName><CourseName>Long A</CourseName></ClassCourseAssignment>
            <ClassCourseAssignment><ClassName>Ч35</ClassName><CourseName>Long A</CourseName></ClassCourseAssignment>
            <ClassCourseAssignment><ClassName>Ж21</ClassName><CourseName>Short</CourseName></ClassCourseAssignment>
            <ClassCourseAssignment><ClassName>Е</ClassName><AllowedOnLeg>1</AllowedOnLeg><AllowedOnLeg>3</AllowedOnLeg><CourseName>Е-1</CourseName><CourseFamily>Е</CourseFamily></ClassCourseAssignment>
            <ClassCourseAssignment><ClassName>Е</ClassName><AllowedOnLeg>2</AllowedOnLeg><CourseName>Е-2A</CourseName><CourseFamily>Е</CourseFamily></ClassCourseAssignment>
            <ClassCourseAssignment><ClassName>Е</ClassName><AllowedOnLeg>2</AllowedOnLeg><CourseName>Е-2B</CourseName><CourseFamily>Е</CourseFamily></ClassCourseAssignment>
          </RaceCourseData>
        </CourseData>
        """;

    [Fact]
    public void CourseData_ClassesShareACourse_AllowedOnLegGivesTheLegs_ScoreIsRead()
    {
        var data = new IofXmlParser().Parse(Courses);
        Assert.Equal(["Long A", "Short", "Е", "Без класу"], data.Courses.Select(x => x.Name));
        Assert.Equal(["Ч21", "Ч35"], data.Courses[0].Classes);
        Assert.Equal(["Ж21"], data.Courses[1].Classes);
        Assert.Empty(data.Courses[3].Classes);

        var relay = data.Courses[2];
        Assert.Equal(["Е"], relay.Classes);
        Assert.True(relay.HasLegs);
        Assert.Equal([(1, "S1 31 F1"), (3, "S1 31 F1"), (2, "S1 32 F1"), (2, "S1 33 F1")],
            relay.AllVariants.Select(v => (v.Leg!.Value, string.Join(' ', v.ControlCodes))));
        Assert.Equal(4, relay.AllVariants.Select(v => v.Code).Distinct().Count());

        Assert.Equal((10, 20), (data.Controls.Single(x => x.Code == "31").Score!.Value, data.Controls.Single(x => x.Code == "32").Score!.Value));
        Assert.Null(data.Controls.Single(x => x.Code == "33").Score);

        // Without «Розділення груп» (the assistant): one course per class, a relay with legs «своя на кожен етап».
        var byClass = data.ByFileClasses();
        Assert.Equal(["Ч21", "Ч35", "Ж21", "Е", "Без класу"], byClass.Courses.Select(x => x.Name));
        Assert.Equal(CourseVariationUse.RelayPerLeg, byClass.Courses.Single(x => x.Name == "Е").VariationUse);
    }

    [Fact]
    public async Task SplitDialog_OffersTheFileClassesAsGroupsAndDefaultsToOwnCoursePerLeg()
    {
        var loc = Sp.GetRequiredService<ILocalizationService>();
        var dialog = new SplitGroupsViewModel(loc, new CourseNameSplitter(), new IofXmlParser().Parse(Courses));
        var shared = dialog.Courses.Single(r => r.OriginalName == "Long A");
        Assert.Equal(["Ч21", "Ч35"], shared.Groups.Select(g => g.Name));
        Assert.True(shared.HasFileClasses);
        Assert.Contains("Ч21, Ч35", shared.FileClassesLabel);
        var relay = dialog.Courses.Single(r => r.OriginalName == "Е");
        Assert.True(relay.IsRelay);
        Assert.True(relay.IsPerLeg);
        Assert.False(relay.IsByBib);

        dialog.ConfirmCommand.Execute(null);
        var result = (await dialog.Completion)!;
        Assert.Equal(["Ч21", "Ч35", "Ж21", "Е", "Без класу"], result.Courses.Select(x => x.Name));
        Assert.Equal(CourseVariationUse.RelayPerLeg, result.Courses.Single(x => x.Name == "Е").VariationUse);
    }

    [Fact]
    public async Task CourseData_ImportsThePerLegRelayAndThePoints_NeverOverwritingPointsWithNothing()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofcls"));
        await c.SelectAsync();
        var data = new IofXmlParser().Parse(Courses).ByFileClasses();
        await Editor.ImportControlPointsAsync(data, replaceAll: true);
        await Editor.ImportGroupsAsync(data, updateExisting: true);

        var points = (await Store.GetControlPointsAsync(c.Folder, c.Day(1).Id)).ToDictionary(p => p.Code);
        Assert.Equal((10, 20, (int?)null), (points["31"].Points!.Value, points["32"].Points!.Value, points["33"].Points));

        var groups = (await Store.GetGroupsAsync(c.Folder)).ToDictionary(g => g.Name);
        Assert.Contains("Ч35", groups.Keys);
        var settings = (await Store.GetGroupDaySettingsAsync(c.Folder, c.Day(1).Id)).Single(s => s.GroupId == groups["Е"].Id);
        Assert.Equal(RelayCourseMode.PerLeg, settings.CourseAssignmentMode);
        Assert.Equal(3, settings.LegCount);
        Assert.Equal(DisciplineId.Relay, settings.DisciplineOverride);
        var variants = (await Store.GetCourseVariantsAsync(c.Folder, c.Day(1).Id)).Where(v => v.GroupId == groups["Е"].Id).ToList();
        Assert.Equal([1, 3, 2, 2], variants.OrderBy(v => v.Order).Select(v => v.Leg!.Value));

        // The same file without scores keeps the points the codes had.
        var noScores = new IofXmlParser().Parse(Courses.Replace("<Score>10</Score>", "").Replace("<Score>20</Score>", "")).ByFileClasses();
        await Editor.ImportControlPointsAsync(noScores, replaceAll: true);
        points = (await Store.GetControlPointsAsync(c.Folder, c.Day(1).Id)).ToDictionary(p => p.Code);
        Assert.Equal((10, 20), (points["31"].Points!.Value, points["32"].Points!.Value));
    }

    [Fact]
    public void CourseData203_ClassShortNameGivesTheClasses()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <CourseData>
              <IOFVersion version="2.0.3"/>
              <StartPoint><StartPointCode>S1</StartPointCode></StartPoint>
              <Control><ControlCode>31</ControlCode></Control>
              <FinishPoint><FinishPointCode>F1</FinishPointCode></FinishPoint>
              <Course><CourseName>Long</CourseName><CourseId>1</CourseId><ClassShortName>Ч21</ClassShortName><ClassShortName>Ч35</ClassShortName>
                <CourseVariation><CourseVariationId>0</CourseVariationId><CourseLength>5000</CourseLength>
                  <StartPointCode>S1</StartPointCode><CourseControl><Sequence>1</Sequence><ControlCode>31</ControlCode></CourseControl>
                  <FinishPointCode>F1</FinishPointCode></CourseVariation></Course>
            </CourseData>
            """;
        var course = Assert.Single(new IofXmlParser().Parse(xml).Courses);
        Assert.Equal(["Ч21", "Ч35"], course.Classes);
    }

    // ---- ClassList: a relay class's legs

    [Fact]
    public async Task ClassList_LegsFillAnEmptyRelayLegCount()
    {
        var xml = $"""
            <ClassList {IofNs}>
              <Class><Name>Е</Name><Leg/><Leg/><Leg/></Class>
              <Class maxNumberOfTeamMembers="2"><Name>Ж-Е</Name></Class>
              <Class><Name>Ч21</Name></Class>
            </ClassList>
            """;
        var classes = IofListReader.ReadClassList(xml)!;
        Assert.Equal([(int?)3, 2, null], classes.Select(x => x.LegCount));

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofcll"), discipline: DisciplineId.Relay);
        await c.AddGroupAsync("Е", "31");
        await c.SelectAsync();
        var preview = await Editor.ImportClassListAsync(classes, apply: false);
        Assert.Equal((2, 1), (preview.Added, preview.Updated));
        await Editor.ImportClassListAsync(classes, apply: true);
        var groups = (await Store.GetGroupsAsync(c.Folder)).ToDictionary(g => g.Name, g => g.Id);
        var settings = (await Store.GetGroupDaySettingsAsync(c.Folder, c.Day(1).Id)).ToDictionary(s => s.GroupId);
        Assert.Equal((3, 2), (settings[groups["Е"]].LegCount!.Value, settings[groups["Ж-Е"]].LegCount!.Value));
        Assert.Null(settings[groups["Ч21"]].LegCount);
    }

    // ---- Another page's file

    [Theory]
    [InlineData("UOFData", XmlImportPage.Participants)]
    [InlineData("EntryList", XmlImportPage.Participants)]
    [InlineData("StartList", XmlImportPage.Participants)]
    [InlineData("ResultList", XmlImportPage.Participants)]
    [InlineData("CourseData", XmlImportPage.Courses)]
    [InlineData("ClassList", XmlImportPage.Classes)]
    [InlineData("OrganisationList", XmlImportPage.Organisations)]
    [InlineData("CompetitorList", XmlImportPage.Unsupported)]
    [InlineData("ServiceRequestList", XmlImportPage.Unsupported)]
    [InlineData("html", XmlImportPage.Unknown)]
    public void XmlImportPages_ByTheRootElement(string root, XmlImportPage page) => Assert.Equal(page, XmlImportPages.Of(root));

    [Theory]
    [InlineData("CourseData", "Import.WrongPage.Courses", XmlImportPage.Participants)]
    [InlineData("ClassList", "Import.WrongPage.Classes", XmlImportPage.Courses)]
    [InlineData("OrganisationList", "Import.WrongPage.Organisations", XmlImportPage.Participants)]
    [InlineData("EntryList", "Import.WrongPage.Participants", XmlImportPage.Courses)]
    [InlineData("UOFData", "Import.WrongPage.Participants", XmlImportPage.Organisations)]
    [InlineData("CompetitorList", "Import.WrongPage.Unsupported", XmlImportPage.Participants)]
    public async Task WrongFile_TheMessageNamesTheRightPage(string root, string messageKey, XmlImportPage page)
    {
        var dialogs = DialogRecorder.Create();
        var shown = await WrongXmlFileHint.ShowAsync($"<{root}/>", Sp.GetRequiredService<ILocalizationService>(), dialogs, page);
        Assert.True(shown);
        var dialog = Assert.IsType<ConfirmDialogViewModel>(Assert.Single(((DialogRecorder)(object)dialogs).Shown));
        Assert.Equal(messageKey, dialog.MessageKey);
        Assert.True(dialog.IsMessage);
        Assert.Contains(root, dialog.Message);
    }

    [Fact]
    public async Task WrongFile_ItsOwnPageOrAnUnknownFileShowsNothing()
    {
        var dialogs = DialogRecorder.Create();
        var loc = Sp.GetRequiredService<ILocalizationService>();
        Assert.False(await WrongXmlFileHint.ShowAsync("<EntryList/>", loc, dialogs, XmlImportPage.Participants));
        Assert.False(await WrongXmlFileHint.ShowAsync("<CourseData/>", loc, dialogs, XmlImportPage.Courses));
        Assert.False(await WrongXmlFileHint.ShowAsync("not xml", loc, dialogs, XmlImportPage.Courses));
        Assert.Empty(((DialogRecorder)(object)dialogs).Shown);
    }

    /// <summary>An <see cref="IDialogService"/> that records the dialogs it is asked to show and answers OK.</summary>
    public class DialogRecorder : DispatchProxy
    {
        public List<object> Shown { get; } = [];

        public static IDialogService Create() => DispatchProxy.Create<IDialogService, DialogRecorder>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (args is { Length: > 0 } && args[0] is { } dialog)
                Shown.Add(dialog);
            return targetMethod?.ReturnType == typeof(Task<bool>) ? Task.FromResult(true)
                : targetMethod?.ReturnType == typeof(Task) ? Task.CompletedTask
                : null;
        }
    }
}
