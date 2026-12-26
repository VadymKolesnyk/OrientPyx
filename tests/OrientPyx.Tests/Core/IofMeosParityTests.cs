using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Iof;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Core;

/// <summary>
/// IOF 3.0 additions for MeOS parity: a relay runner's place and gap on the leg and on
/// the course, relay legs as persons for RouteGadget, the day's CourseData export (approved file, schema, back through the
/// course import), a start per day in a StartList, the person-id issuer to match an entry file by, and the ClassList /
/// OrganisationList imports.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class IofMeosParityTests
{
    private static readonly XNamespace Ns = IofDataStandard.Namespace;
    private static readonly DateTimeOffset CreateTime = new(2026, 6, 6, 20, 0, 0, CompetitionBuilder.Offset);

    private readonly ITestOutputHelper _output;

    public IofMeosParityTests(ITestOutputHelper output) => _output = output;

    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IIofExportBuilder Builder => Sp.GetRequiredService<IIofExportBuilder>();
    private static IIofXmlWriter Writer => Sp.GetRequiredService<IIofXmlWriter>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();
    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    private static IofExportOptions Options(bool legsAsPersons = false) =>
        new(null, IofOrganisationSource.Club, true, "Естафета тесту", "OrientPyx test", CreateTime, "День",
            legsAsPersons, "етап");

    private static XDocument Parse(byte[] bytes) => XDocument.Parse(Encoding.UTF8.GetString(bytes));

    // ---- relay: the leg's place and the course's place (plan §1.1–1.2)

    // Three teams of three legs from a mass start at 11:00; leg 2 runs one of two courses («2A» / «2B», «своя на кожен
    // етап»). Leg 1: A and D tie (20:00), G 25:00. Leg 2: B 25:00 on 2A, E 30:00 on 2B, H mispunches. Leg 3: F 15:00,
    // C 20:00, I 30:00.
    internal static async Task<CompetitionBuilder> RelayAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofleg"), name: "Естафета тесту");
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("Е", "S1 31 32 33 F1", s =>
        {
            s.DisciplineOverride = DisciplineId.Relay;
            s.LegCount = 3;
            s.MassStartTime = T(11, 0);
        });
        await c.SetRelayCourseModeAsync("Е", 1, RelayCourseMode.PerLeg);
        await c.SetLegCoursesAsync("Е", 1,
            ("1", 1, "S1 31 32 33 F1"), ("2A", 2, "S1 31 32 33 F1"), ("2B", 2, "S1 33 32 31 F1"), ("3", 3, "S1 31 32 33 F1"));

        var runners = new[]
        {
            ("A", "501"), ("B", "502"), ("C", "503"), ("D", "511"), ("E", "512"), ("F", "513"), ("G", "521"), ("H", "522"), ("I", "523")
        };
        foreach (var (name, chip) in runners)
            await c.AddRunnerAsync($"Бігун {name}", "", chip, "Е");
        await c.AddRelayTeamAsync("Е", 101, "Перша", 1, ("Бігун A", 1), ("Бігун B", 2), ("Бігун C", 3));
        await c.AddRelayTeamAsync("Е", 102, "Друга", 1, ("Бігун D", 1), ("Бігун E", 2), ("Бігун F", 3));
        await c.AddRelayTeamAsync("Е", 103, "Третя", 1, ("Бігун G", 1), ("Бігун H", 2), ("Бігун I", 3));

        await LegReadoutAsync(c, "501", "31 32 33", T(11, 0), T(11, 20));
        await LegReadoutAsync(c, "502", "31 32 33", T(11, 20), T(11, 45));
        await LegReadoutAsync(c, "503", "31 32 33", T(11, 45), T(12, 5));
        await LegReadoutAsync(c, "511", "31 32 33", T(11, 0), T(11, 20));
        await LegReadoutAsync(c, "512", "33 32 31", T(11, 20), T(11, 50));
        await LegReadoutAsync(c, "513", "31 32 33", T(11, 50), T(12, 5));
        await LegReadoutAsync(c, "521", "31 32 33", T(11, 0), T(11, 25));
        await LegReadoutAsync(c, "522", "31 33", T(11, 25), T(11, 40));
        await LegReadoutAsync(c, "523", "31 32 33", T(11, 40), T(12, 10));
        await c.SelectAsync();
        return c;
    }

    // A read-out with no start box, its punches spread from the leg's start to the finish.
    private static async Task LegReadoutAsync(CompetitionBuilder c, string chip, string punches, TimeSpan legStart, TimeSpan finish)
    {
        var start = c.Date + legStart;
        var codes = punches.Split(' ');
        var leg = (c.Date + finish - start) / (codes.Length + 1);
        await Store.AddFinishReadoutsAsync(c.Folder,
        [
            new FinishReadout
            {
                EventDayId = c.Day(1).Id, Order = int.Parse(chip), ChipNumber = chip, StartTime = null,
                FinishTime = c.Date + finish, Punches = punches,
                PunchTimes = string.Join(',', codes.Select((code, k) => $"{code}@{(start + leg * (k + 1)).UtcTicks}")),
                ContentKey = $"{c.Summary.Identifier}-{chip}", CreatedAt = c.Date + finish
            }
        ]);
    }

    private static async Task<byte[]> RelayResultsAsync(CompetitionBuilder c, bool legsAsPersons)
    {
        var data = await Editor.GetIofExportDataAsync([c.Day(1).Id], IofListKind.ResultList);
        return Writer.Write(Builder.BuildResultList(data, Options(legsAsPersons)));
    }

    private static XElement MemberResult(XDocument doc, string given) =>
        doc.Descendants(Ns + "TeamMemberResult").Single(m =>
            (string?)m.Element(Ns + "Person")!.Element(Ns + "Name")!.Element(Ns + "Given") == given).Element(Ns + "Result")!;

    private static (string? Position, string? Behind) Rank(XElement result, string type) =>
        ((string?)result.Elements(Ns + "Position").SingleOrDefault(p => (string?)p.Attribute("type") == type),
         (string?)result.Elements(Ns + "TimeBehind").SingleOrDefault(p => (string?)p.Attribute("type") == type));

    [Fact]
    public async Task Relay_LegAndCoursePlaces_TiesShareAPlaceAndAMispunchHasNone()
    {
        var c = await RelayAsync();
        var bytes = await RelayResultsAsync(c, legsAsPersons: false);
        Checks.IsIofXml(bytes);
        var doc = Parse(bytes);

        Assert.Equal(("1", "0"), Rank(MemberResult(doc, "A"), "Leg"));
        Assert.Equal(("1", "0"), Rank(MemberResult(doc, "D"), "Leg"));       // the same time shares the place
        Assert.Equal(("3", "300"), Rank(MemberResult(doc, "G"), "Leg"));      // the next place is skipped
        Assert.Equal(("1", "0"), Rank(MemberResult(doc, "B"), "Leg"));
        Assert.Equal(("2", "300"), Rank(MemberResult(doc, "E"), "Leg"));
        Assert.Equal(((string?)null, (string?)null), Rank(MemberResult(doc, "H"), "Leg")); // MP: no place
        Assert.Equal(("1", "0"), Rank(MemberResult(doc, "F"), "Leg"));
        Assert.Equal(("2", "300"), Rank(MemberResult(doc, "C"), "Leg"));
        Assert.Equal(("3", "900"), Rank(MemberResult(doc, "I"), "Leg"));

        // The legs run named courses: each runner is also placed among the runners of their course.
        Assert.Equal(("1", "0"), Rank(MemberResult(doc, "B"), "Course"));     // 2A
        Assert.Equal(("1", "0"), Rank(MemberResult(doc, "E"), "Course"));     // 2B — alone on it
        Assert.Equal(("3", "300"), Rank(MemberResult(doc, "G"), "Course"));   // leg 1's own course = the leg
        // Every TimeBehind before every Position (the schema's order); a person-level Position never on a member.
        var names = MemberResult(doc, "B").Elements().Select(e => e.Name.LocalName).ToList();
        Assert.True(names.LastIndexOf("TimeBehind") < names.IndexOf("Position"));
    }

    [Fact]
    public async Task Relay_LegsAsPersons_AClassPerLegWithTheLegPlace()
    {
        var c = await RelayAsync();
        var bytes = await RelayResultsAsync(c, legsAsPersons: true);
        Checks.IsIofXml(bytes);
        AssertGolden("iof-resultlist-relay-legs.xml", bytes);
        var doc = Parse(bytes);

        Assert.Empty(doc.Descendants(Ns + "TeamResult"));
        Assert.Equal(["Е — етап 1", "Е — етап 2", "Е — етап 3"],
            doc.Descendants(Ns + "ClassResult").Select(cr => (string)cr.Element(Ns + "Class")!.Element(Ns + "Name")!));
        var leg2 = doc.Descendants(Ns + "ClassResult").Single(cr => (string?)cr.Element(Ns + "Class")!.Element(Ns + "Name") == "Е — етап 2");
        var persons = leg2.Elements(Ns + "PersonResult").ToList();
        Assert.Equal(["B", "E", "H"], persons.Select(p => (string)p.Element(Ns + "Person")!.Element(Ns + "Name")!.Element(Ns + "Given")!));
        var e = persons[1].Element(Ns + "Result")!;
        Assert.Equal(("2", "300"), ((string?)e.Element(Ns + "Position"), (string?)e.Element(Ns + "TimeBehind")));
        Assert.Equal("Е_2B", (string?)e.Element(Ns + "Course")!.Element(Ns + "Name"));
        Assert.Equal("2026-06-06T11:20:00+03:00", (string?)e.Element(Ns + "StartTime"));   // the hand-over
        Assert.Equal(["33", "32", "31"], e.Elements(Ns + "SplitTime").Select(s => (string)s.Element(Ns + "ControlCode")!));
        Assert.Equal("MissingPunch", (string?)persons[2].Element(Ns + "Result")!.Element(Ns + "Status"));
    }

    // ---- CourseData (plan §1.3)

    // A set course with map positions, a scatter group, a «mixed» one and a relay whose legs run a course by number.
    internal static async Task<CompetitionBuilder> CoursesAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofcd"), name: "Кубок дистанцій");
        var points = await c.AddControlsAsync(1, "S1", "31", "32", "33", "34", "35", "F1");
        foreach (var (point, i) in points.Select((p, i) => (p, i)))
        {
            point.MapScale = 10000;
            point.MapX = 20 + 15 * i;
            point.MapY = 200 - 10 * i;
            await Store.UpdateControlPointAsync(c.Folder, point);
        }
        await c.AddGroupAsync("Ч21", "S1 31 32 33 F1", s => s.DistanceKm = 3.4m);
        await c.AddGroupAsync("Ж21", "S1 31 32 33 F1", s => s.DisciplineOverride = DisciplineId.Scatter);
        await c.SetCourseVariantsAsync("Ж21", 1, ("A", "S1 31 32 33 F1"), ("B", "S1 33 32 31 F1"));
        await c.AddGroupAsync("Мікс", "31 [1: 32 33] [2: 34 35]", s => s.DisciplineOverride = DisciplineId.Mixed);
        await c.AddGroupAsync("Е", "S1 31 32 33 F1", s => { s.DisciplineOverride = DisciplineId.Relay; s.LegCount = 2; });
        await c.SetRelayCourseModeAsync("Е", 1, RelayCourseMode.ByBib);
        await c.SetCourseVariantsAsync("Е", 1, ("A", "S1 31 32 33 F1"), ("B", "S1 34 35 F1"));
        foreach (var name in new[] { "Р1", "Р2" })
            await c.AddRunnerAsync(name, "", "", "Е");
        await c.AddRelayTeamAsync("Е", 7, "Сокіл", 1, ("Р1", 1), ("Р2", 2));
        var day = c.Day(1).Id;
        var relay = c.Groups["Е"].Id;
        await Store.UpsertLegCourseAssignmentsAsync(c.Folder, day,
        [
            new LegCourseAssignment { EventDayId = day, GroupId = relay, TeamNumber = 7, Leg = 1, CourseKey = "A" },
            new LegCourseAssignment { EventDayId = day, GroupId = relay, TeamNumber = 7, Leg = 2, CourseKey = "B" },
        ]);
        await c.SelectAsync();
        return c;
    }

    private static async Task<byte[]> CourseDataAsync(CompetitionBuilder c)
    {
        var data = await Editor.GetIofCourseExportDataAsync(c.Day(1).Id);
        return Writer.Write(Builder.BuildCourseData(data, "OrientPyx test", CreateTime));
    }

    [Fact]
    public async Task CourseData_CarriesTheClimbBothWays()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofclimb"));
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1", s => s.ClimbMeters = 180);
        await c.AddGroupAsync("Ж21", "S1 31 F1");
        await c.SelectAsync();
        var bytes = await CourseDataAsync(c);
        Checks.IsIofXml(bytes);
        var courses = new IofXmlParser().Parse(System.Text.Encoding.UTF8.GetString(bytes)).Courses;
        Assert.Equal(180, courses.Single(x => x.Name == "Ч21").Climb);
        Assert.Null(courses.Single(x => x.Name == "Ж21").Climb);
    }

    [Fact]
    public async Task CourseData_MatchesTheApprovedFileAndTheSchema()
    {
        var c = await CoursesAsync();
        var bytes = await CourseDataAsync(c);
        Checks.IsIofXml(bytes);
        AssertGolden("iof-coursedata.xml", bytes);

        var doc = Parse(bytes);
        var race = doc.Root!.Element(Ns + "RaceCourseData")!;
        Assert.Null(race.Attribute("raceNumber"));                                     // one day
        Assert.Equal("10000", (string?)race.Element(Ns + "Map")!.Element(Ns + "Scale"));
        var men = race.Elements(Ns + "Course").Single(x => (string?)x.Element(Ns + "Name") == "Ч21");
        Assert.Equal("3400", (string?)men.Element(Ns + "Length"));
        Assert.Equal(["Start", "Control", "Control", "Control", "Finish"],
            men.Elements(Ns + "CourseControl").Select(cc => (string)cc.Attribute("type")!));
        Assert.Null(men.Element(Ns + "Climb"));
        // «Мікс»: one of 32 / 33 in one CourseControl, 34 and 35 in any order.
        var mixed = race.Elements(Ns + "Course").Single(x => (string?)x.Element(Ns + "Name") == "Мікс");
        var steps = mixed.Elements(Ns + "CourseControl").ToList();
        Assert.Equal(["32", "33"], steps[2].Elements(Ns + "Control").Select(x => x.Value));
        Assert.Equal(["true", "true"], steps.Skip(3).Take(2).Select(s => (string?)s.Attribute("randomOrder")));
        // The relay's number 7: leg 1 → «Е_A», leg 2 → «Е_B».
        var team = race.Element(Ns + "TeamCourseAssignment")!;
        Assert.Equal("7", (string?)team.Element(Ns + "BibNumber"));
        Assert.Equal(["Е_A", "Е_B"], team.Elements(Ns + "TeamMemberCourseAssignment").Select(m => (string)m.Element(Ns + "CourseName")!));
    }

    [Fact]
    public async Task CourseData_ReadsBackIntoTheSameCourses()
    {
        var c = await CoursesAsync();
        var parsed = Sp.GetRequiredService<IIofXmlParser>().Parse(Encoding.UTF8.GetString(await CourseDataAsync(c)));

        Assert.Equal(10000, parsed.MapScale);
        Assert.Equal(["S1", "31", "32", "33", "34", "35", "F1"], parsed.Controls.Select(x => x.Code));
        Assert.Equal(ControlPointType.Start, parsed.Controls[0].Type);
        Assert.NotNull(parsed.Controls[1].Latitude);
        Assert.Equal(35d, parsed.Controls[1].MapX);

        var men = parsed.Courses.Single(x => x.Name == "Ч21");
        Assert.Equal(["S1", "31", "32", "33", "F1"], men.ControlCodes);
        var women = parsed.Courses.Single(x => x.Name == "Ж21");
        Assert.Equal(["A", "B"], women.Variants.Select(v => v.Code));
        Assert.Equal(["S1", "33", "32", "31", "F1"], women.Variants[1].ControlCodes);
        Assert.Equal("31 [1: 32 33] [2: 34 35]", parsed.Courses.Single(x => x.Name == "Мікс").Pattern);
        var relay = parsed.Courses.Single(x => x.Name == "Е");
        var combination = Assert.Single(relay.TeamCombinations);
        Assert.Equal((7, "A", "B"), (combination.Number, combination.Legs.Single(l => l.Leg == 1).Code, combination.Legs.Single(l => l.Leg == 2).Code));
        // Each course comes back with the class its ClassCourseAssignment names.
        Assert.Equal(["Ч21", "Ж21", "Мікс", "Е"],
            new[] { men, women, parsed.Courses.Single(x => x.Name == "Мікс"), relay }.Select(x => string.Join(",", x.Classes)));
        Assert.False(relay.HasLegs);
    }

    [Fact]
    public async Task CourseData_PerLegRelayReadsBackAsItsOwnCoursePerLeg()
    {
        var source = await RelayAsync();
        var parsed = Sp.GetRequiredService<IIofXmlParser>().Parse(Encoding.UTF8.GetString(await CourseDataAsync(source)));
        var relay = parsed.Courses.Single(x => x.Name == "Е");
        Assert.Equal(["Е"], relay.Classes);
        Assert.True(relay.HasLegs);
        Assert.Equal([("1", 1), ("2A", 2), ("2B", 2), ("3", 3)], relay.AllVariants.Select(v => (v.Code, v.Leg!.Value)));

        // Back through the course import: the same group, «своя на кожен етап», the same legs.
        var target = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofleg2"));
        await target.SelectAsync();
        var data = parsed.ByFileClasses();
        await Editor.ImportControlPointsAsync(data, replaceAll: true);
        await Editor.ImportGroupsAsync(data, updateExisting: true);
        var group = (await Store.GetGroupsAsync(target.Folder)).Single(g => g.Name == "Е");
        var settings = (await Store.GetGroupDaySettingsAsync(target.Folder, target.Day(1).Id)).Single(s => s.GroupId == group.Id);
        Assert.Equal((RelayCourseMode.PerLeg, 3), (settings.CourseAssignmentMode, settings.LegCount!.Value));
        var variants = (await Store.GetCourseVariantsAsync(target.Folder, target.Day(1).Id)).Where(v => v.GroupId == group.Id);
        Assert.Equal([("1", 1, "S1 31 32 33 F1"), ("2A", 2, "S1 31 32 33 F1"), ("2B", 2, "S1 33 32 31 F1"), ("3", 3, "S1 31 32 33 F1")],
            variants.OrderBy(v => v.Order).Select(v => (v.Code, v.Leg!.Value, v.CourseOrder)));
    }

    [Fact]
    public async Task CourseData_TheServiceNamesTheEventAndTheDay()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofcd2"), dayCount: 2, name: "Два дні");
        await c.AddControlsAsync(2, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1");
        await c.SelectAsync(2);
        var bytes = await Sp.GetRequiredService<IIofExportService>().BuildCourseDataAsync(c.Day(2).Id, "День");
        Checks.IsIofXml(bytes);
        var doc = Parse(bytes);
        Assert.Equal("Два дні — День 2", (string?)doc.Root!.Element(Ns + "Event")!.Element(Ns + "Name"));
        Assert.Equal("2", (string?)doc.Root.Element(Ns + "RaceCourseData")!.Attribute("raceNumber"));
        Assert.Null(doc.Root.Element(Ns + "RaceCourseData")!.Element(Ns + "Map"));        // no scale known
    }

    // ---- StartList: a start per day (plan §1.4)

    [Fact]
    public async Task StartList_TwoDaysExportedAndImportedBackKeepEachDaysStart()
    {
        var source = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofst"), dayCount: 2, name: "Два старти");
        await source.AddGroupAsync("Ч21", "31");
        await source.AddRunnerAsync("Іваненко Петро", "1", "101", "Ч21", T(10, 5));
        await source.UpdateLinkAsync("Іваненко Петро", 2, l => l.StartTime = T(11, 20));
        await source.SelectAsync();
        var xml = Encoding.UTF8.GetString(await Sp.GetRequiredService<IIofExportService>()
            .BuildAsync(new IofExportRequest(IofListKind.StartList, [source.Day(1).Id, source.Day(2).Id], "День")));

        var data = new UofXmlParser().Parse(xml);
        var runner = Assert.Single(data.Participants);
        Assert.Equal((T(10, 5), T(11, 20)), (runner.StartTimeOn(1), runner.StartTimeOn(2)));

        var target = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofst2"), dayCount: 2);
        await target.AddGroupAsync("Ч21", "31");
        await target.SelectAsync();
        await Editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        var row = Assert.Single(await Editor.GetParticipantRosterAsync());
        Assert.Equal([T(10, 5), T(11, 20)], row.Days.OrderBy(d => d.DayNumber).Select(d => d.StartTime!.Value));

        // «лише поточний день» on day 2 with «Старт» takes that day's own start.
        await target.SelectAsync(2);
        await Editor.ImportParticipantsAsync(new UofXmlParser().Parse(xml.Replace("11:20:00", "11:30:00")), clearFirst: false,
            ParticipantImportScope.CurrentDay(2, ParticipantLinkField.FullName, ParticipantUpdateFields.StartTime));
        row = Assert.Single(await Editor.GetParticipantRosterAsync());
        Assert.Equal([T(10, 5), T(11, 30)], row.Days.OrderBy(d => d.DayNumber).Select(d => d.StartTime!.Value));
    }

    [Theory]
    [InlineData("2026-07-12T10:00:00+03:00", "10:00")]
    [InlineData("2026-07-12T10:00:00+01:00", "10:00")]                     // another zone: still the file's clock
    [InlineData("2026-07-12T10:00:00", "10:00")]
    [InlineData("2026-07-12T07:00:00Z", "10:00")]                          // summer time
    [InlineData("2026-01-12T08:00:00Z", "10:00")]                          // winter time
    [InlineData("2026-07-12T22:30:00Z", "01:30")]                          // past midnight
    public void StartTime_OnlyAUtcOneBecomesLocal(string text, string clock)
    {
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kiev");
        Assert.Equal(TimeSpan.Parse(clock), IofDateTimeText.Clock(text, kyiv));
    }

    [Fact]
    public void StartList_AUtcStart_IsReadInTheComputersZone()
    {
        var data = new UofXmlParser().Parse("""
            <StartList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0"><ClassStart><Class><Name>Ч21</Name></Class>
              <PersonStart><Person><Name><Family>Коваль</Family><Given>Олег</Given></Name></Person><Start><StartTime>2026-07-12T07:00:00Z</StartTime></Start></PersonStart>
            </ClassStart></StartList>
            """);
        var local = new DateTimeOffset(2026, 7, 12, 7, 0, 0, TimeSpan.Zero).ToLocalTime().TimeOfDay;
        Assert.Equal(local, Assert.Single(data.Participants).StartTime);
    }

    // ---- the person-id issuer (plan §1.5)

    private const string TwoIssuers = """
        <EntryList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
          <PersonEntry><Person><Id type="FSOU">F1</Id><Id type="IOF">500</Id><Name><Family>Петренко</Family><Given>Иван</Given></Name></Person>
            <Class><Name>Ч21</Name></Class></PersonEntry>
          <PersonEntry><Person><Id type="IOF">600</Id><Name><Family>Коваль</Family><Given>Олег</Given></Name></Person>
            <Class><Name>Ч21</Name></Class></PersonEntry>
        </EntryList>
        """;

    [Fact]
    public async Task EntryList_SeveralIdIssuers_TheChosenOneMatchesTheRunners()
    {
        var data = new UofXmlParser().Parse(TwoIssuers);
        var types = IofPersonIds.Types(data);
        Assert.Equal([("FSOU", 1), ("IOF", 2)], types.Select(t => (t.Type, t.Count)));
        Assert.Equal("FSOU", IofPersonIds.DefaultType(types));
        Assert.True(IofPersonIds.NeedsChoice(data));
        // The second runner's only id is taken whatever its type — as read and with any issuer chosen.
        Assert.Equal(["F1", "600"], data.Participants.Select(p => p.FsouCode));
        Assert.Equal(["F1", "600"], IofPersonIds.MatchBy(data, "FSOU").Participants.Select(p => p.FsouCode));

        var byIof = IofPersonIds.MatchBy(data, "IOF");
        Assert.Equal(["500", "600"], byIof.Participants.Select(p => p.FsouCode));

        // The competition knows the runner by the IOF id (another spelling of the name): the IOF choice merges them.
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofid"));
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("Петренко Іван", "1", "", "Ч21", configure: p => p.FsouCode = "500");
        await c.SelectAsync();
        await Editor.ImportParticipantsAsync(byIof, clearFirst: false, ParticipantImportScope.AllDays);
        var roster = await Editor.GetParticipantRosterAsync();
        Assert.Equal(2, roster.Count);
        Assert.Contains(roster, r => r.FsouCode == "500");
        Assert.Contains(roster, r => r.FullName == "Коваль Олег" && r.FsouCode == "600");
    }

    [Theory]
    [InlineData("EntryList")]
    [InlineData("ResultList")]
    public void PersonIds_TheOnlyOneIsTakenWhateverItsType_SeveralLeaveAChoice(string root)
    {
        string Person(string ids, string family)
        {
            var person = $"<Person>{ids}<Name><Family>{family}</Family><Given>Іван</Given></Name></Person>";
            return root == "EntryList"
                ? $"<PersonEntry>{person}<Class><Name>Ч21</Name></Class></PersonEntry>"
                : $"<ClassResult><Class><Name>Ч21</Name></Class><PersonResult>{person}<Result><Status>OK</Status></Result></PersonResult></ClassResult>";
        }
        UofParticipantData Read(params string[] ids) => new UofXmlParser().Parse(
            $"<{root} xmlns=\"http://www.orienteering.org/datastandard/3.0\" iofVersion=\"3.0\">"
            + string.Concat(ids.Select((id, i) => Person(id, "Бігун" + i))) + $"</{root}>");

        var single = Read("<Id>1</Id>", "<Id type=\"IOF\">2</Id>", "<Id type=\"Eventor\">3</Id>", "<Id type=\"IOF\"></Id>");
        Assert.False(IofPersonIds.NeedsChoice(single));
        Assert.Equal(["1", "2", "3", ""], single.Participants.Select(p => p.FsouCode));

        // An id without a type is a choice too.
        var several = Read("<Id>1</Id><Id type=\"IOF\">2</Id>", "<Id type=\"Eventor\">3</Id>");
        Assert.True(IofPersonIds.NeedsChoice(several));
        Assert.Equal(["", "3"], several.Participants.Select(p => p.FsouCode));
        Assert.Equal(["1", "3"], IofPersonIds.MatchBy(several, "").Participants.Select(p => p.FsouCode));
        Assert.Equal(["2", "3"], IofPersonIds.MatchBy(several, "IOF").Participants.Select(p => p.FsouCode));
    }

    // ---- ClassList and OrganisationList (plan §1.6–1.7)

    [Fact]
    public async Task ClassList_AddsTheMissingGroupsAndFillsAnEmptyAgeWindow()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofcl"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        var store = Store;
        var other = new Group { Name = "Ж35" };
        await store.AddGroupAsync(c.Folder, other);                       // in the competition, on no day yet
        await c.SelectAsync();
        var classes = IofListReader.ReadClassList("""
            <ClassList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
              <Class minAge="21"><Name>ч21</Name></Class>
              <Class maxAge="16"><Name>Ж16</Name></Class>
              <Class><Name>Ч18</Name></Class>
              <Class minAge="35"><Name>Ж35</Name></Class>
              <Class><Name> </Name></Class>
            </ClassList>
            """);
        Assert.NotNull(classes);
        Assert.Equal(4, classes.Count);

        var preview = await Editor.ImportClassListAsync(classes, apply: false);
        Assert.Equal(new IofClassListImport(3, 1, 0), preview);
        Assert.Single(await Editor.GetGroupDayRowsAsync());               // nothing written yet

        Assert.Equal(preview, await Editor.ImportClassListAsync(classes, apply: true));
        Assert.Equal(["Ч21", "Ж16", "Ч18", "Ж35"], (await Editor.GetGroupDayRowsAsync()).Select(g => g.Name));
        var groups = (await Editor.GetGroupsAsync()).ToDictionary(g => g.Name);
        Assert.Equal(((int?)null, (int?)2005), (groups["Ч21"].MinBirthYear, groups["Ч21"].MaxBirthYear));
        Assert.Equal(((int?)2010, (int?)null), (groups["Ж16"].MinBirthYear, groups["Ж16"].MaxBirthYear));
        Assert.Equal(((int?)2008, (int?)null), (groups["Ч18"].MinBirthYear, groups["Ч18"].MaxBirthYear)); // from the name
        Assert.Equal(other.Id, groups["Ж35"].Id);
        Assert.Equal((int?)1991, groups["Ж35"].MaxBirthYear);

        // Again: everything is there.
        Assert.Equal(new IofClassListImport(0, 0, 4), await Editor.ImportClassListAsync(classes, apply: true));
    }

    [Fact]
    public async Task OrganisationList_AddsOnlyTheNewClubsAndRegions()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofol"));
        await Store.AddRegionAsync(c.Folder, new Region { Name = "Київська" });
        await Store.AddClubAsync(c.Folder, new Club { Name = "Азимут" });
        await c.SelectAsync();
        var organisations = IofListReader.ReadOrganisationList("""
            <OrganisationList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
              <Organisation type="NationalRegion"><Name>київська</Name></Organisation>
              <Organisation type="NationalRegion"><Name>Львівська</Name></Organisation>
              <Organisation type="Club"><Name>Азимут</Name></Organisation>
              <Organisation type="Club"><Name>Вертикаль</Name></Organisation>
              <Organisation><Name>Школа 5</Name></Organisation>
            </OrganisationList>
            """);
        Assert.NotNull(organisations);
        Assert.Null(IofListReader.ReadOrganisationList("<ClassList/>"));

        Assert.Equal(new IofOrganisationImport(2, 1, 2), await Editor.ImportOrganisationsAsync(organisations, apply: false));
        Assert.Single(await Editor.GetClubsAsync());
        Assert.Equal(new IofOrganisationImport(2, 1, 2), await Editor.ImportOrganisationsAsync(organisations, apply: true));
        Assert.Equal(["Азимут", "Вертикаль", "Школа 5"], (await Editor.GetClubsAsync()).Select(x => x.Name).Order());
        Assert.Equal(["Київська", "Львівська"], (await Editor.GetRegionsAsync()).Select(x => x.Name).Order());
        Assert.Equal(new IofOrganisationImport(0, 0, 5), await Editor.ImportOrganisationsAsync(organisations, apply: true));
    }

    // The approved file in the source tree; a missing one is written there (approve it by keeping it), a mismatch
    // writes <name>.actual.xml into the run's results folder.
    private void AssertGolden(string name, byte[] actual)
    {
        var golden = Path.Combine(TestEnvironment.RepoRoot, "tests", "OrientPyx.Tests", "Golden", name);
        if (!File.Exists(golden))
        {
            File.WriteAllBytes(golden, actual);
            _output.WriteLine($"no approved {name} yet — written to {golden}");
            return;
        }
        var expected = File.ReadAllText(golden, Encoding.UTF8).Replace("\r\n", "\n");
        if (expected == Encoding.UTF8.GetString(actual))
            return;
        Directory.CreateDirectory(TestEnvironment.ResultsDir);
        var actualPath = Path.Combine(TestEnvironment.ResultsDir, Path.ChangeExtension(name, ".actual.xml"));
        File.WriteAllBytes(actualPath, actual);
        Assert.Fail($"{name} differs from {golden} — actual written to {actualPath}");
    }
}
