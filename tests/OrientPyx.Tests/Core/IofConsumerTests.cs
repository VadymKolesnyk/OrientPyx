using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The IOF XML 3.0 files as their real consumers read them: RouteGadget 2 (results and courses), LiveResults Client (the
/// folder-watching IOF reader) and MeOS (its StartList / CourseData import). Each consumer's reading rules are emulated
/// here from its own source, so a change that would break one of them fails a test without the network; the files are
/// also written to &lt;c&gt;TestResults/&amp;lt;run&amp;gt;/consumers&lt;/c&gt; for the real parsers (&lt;c&gt;scripts/consumers&lt;/c&gt;).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class IofConsumerTests
{
    private static readonly XNamespace Ns = IofDataStandard.Namespace;
    private static readonly DateTimeOffset CreateTime = new(2026, 6, 6, 20, 0, 0, CompetitionBuilder.Offset);

    private readonly ITestOutputHelper _output;

    public IofConsumerTests(ITestOutputHelper output) => _output = output;

    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IIofExportBuilder Builder => Sp.GetRequiredService<IIofExportBuilder>();
    private static IIofXmlWriter Writer => Sp.GetRequiredService<IIofXmlWriter>();
    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    private static IofExportOptions Options(bool legsAsPersons = false, IofOrganisationSource organisation = IofOrganisationSource.Club) =>
        new(null, organisation, true, "Кубок споживачів", "OrientPyx test", CreateTime, "День", legsAsPersons, "етап");

    private static async Task<byte[]> ResultListAsync(CompetitionBuilder c, IofExportOptions options, params int[] days)
    {
        var ids = (days.Length == 0 ? [1] : days).Select(n => c.Day(n).Id).ToList();
        return Writer.Write(Builder.BuildResultList(await Editor.GetIofExportDataAsync(ids, IofListKind.ResultList), options));
    }

    private static async Task<byte[]> StartListAsync(CompetitionBuilder c, IofExportOptions options, params int[] days)
    {
        var ids = (days.Length == 0 ? [1] : days).Select(n => c.Day(n).Id).ToList();
        return Writer.Write(Builder.BuildStartList(await Editor.GetIofExportDataAsync(ids, IofListKind.StartList), options));
    }

    private static async Task<byte[]> CourseDataAsync(CompetitionBuilder c) =>
        Writer.Write(Builder.BuildCourseData(await Editor.GetIofCourseExportDataAsync(c.Day(1).Id), "OrientPyx test", CreateTime));

    // A «mixed» group: one of 32 / 33, then 34 and 35 in any order; an OK run and a mispunch.
    private static async Task<CompetitionBuilder> MixedAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("iofmix"), name: "Мікс тесту");
        var store = Sp.GetRequiredService<IEventStore>();
        var club = new Club { Name = "Азимут" };
        await store.AddClubAsync(c.Folder, club);
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "34", "35", "F1");
        await c.AddGroupAsync("Мікс", "31 [1: 32 33] [2: 34 35]", s => s.DisciplineOverride = DisciplineId.Mixed);
        await c.AddRunnerAsync("Мельник Ірина", "1", "601", "Мікс", T(10, 0), p => p.ClubId = club.Id);
        await c.AddRunnerAsync("Кравець Іван", "2", "602", "Мікс", T(10, 2), p => p.ClubId = club.Id);
        await c.AddReadoutAsync(1, "601", "31 33 35 34", T(10, 0), T(10, 20));
        await c.AddReadoutAsync(1, "602", "31 34", T(10, 2), T(10, 15));
        await c.SelectAsync();
        return c;
    }

    /// <summary>Every file the consumers get, written to the run's results folder for the real parsers.</summary>
    internal static async Task<IReadOnlyDictionary<string, byte[]>> ConsumerFilesAsync()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var one = await IofXmlExportTests.BuildAsync();
        files["resultlist.xml"] = await ResultListAsync(one, Options());
        files["resultlist-legs.xml"] = await ResultListAsync(one, Options(legsAsPersons: true));
        files["resultlist-region.xml"] = await ResultListAsync(one, Options(organisation: IofOrganisationSource.Region));
        files["startlist.xml"] = await StartListAsync(one, Options());
        // With the program's own Extensions: every parser must read the file as without them.
        files["resultlist-ua.xml"] = await ResultListAsync(one, Options() with { Extensions = true });
        files["startlist-ua.xml"] = await StartListAsync(one, Options() with { Extensions = true });
        var two = await IofXmlExportTests.BuildAsync(dayCount: 2);
        files["resultlist-2days.xml"] = await ResultListAsync(two, Options(), 1, 2);
        files["startlist-2days.xml"] = await StartListAsync(two, Options(), 1, 2);
        var relay = await IofMeosParityTests.RelayAsync();
        files["relay-resultlist.xml"] = await ResultListAsync(relay, Options());
        files["relay-legs.xml"] = await ResultListAsync(relay, Options(legsAsPersons: true));
        files["relay-startlist.xml"] = await StartListAsync(relay, Options());
        var mixed = await MixedAsync();
        files["mixed-resultlist.xml"] = await ResultListAsync(mixed, Options());
        var courses = await IofMeosParityTests.CoursesAsync();
        files["coursedata.xml"] = await CourseDataAsync(courses);
        files["coursedata-startlist.xml"] = await StartListAsync(courses, Options());
        return files;
    }

    private static readonly Lazy<Task<IReadOnlyDictionary<string, byte[]>>> Files = new(ConsumerFilesAsync);

    private static async Task<XDocument> FileAsync(string name) =>
        XDocument.Load(new MemoryStream((await Files.Value)[name]));

    private static string? Text(XElement? e, params string[] path)
    {
        foreach (var name in path)
            e = e?.Element(Ns + name);
        return e?.Value;
    }

    private static readonly string[] ResultLists =
        ["resultlist.xml", "resultlist-legs.xml", "resultlist-region.xml", "resultlist-2days.xml", "relay-resultlist.xml",
         "relay-legs.xml", "mixed-resultlist.xml", "resultlist-ua.xml"];

    // RouteGadget 2 (resultparseriofv3.js) reads every PersonResult with getElementsByTagName: the first «Given» / «Family»
    // (it fails without them), and in the person's LAST Result the first «Time», «Position», «Status», «StartTime»,
    // «FinishTime» below it; a SplitTime with no attribute is a split, status="Missing" a 0, any other attribute is skipped.
    // Relay teams (TeamResult) it does not read at all — «етапи окремими учасниками» gives it a class per leg.
    [Fact]
    public async Task RouteGadget_ReadsEveryPersonResultAsWritten()
    {
        foreach (var name in ResultLists)
        {
            var doc = await FileAsync(name);
            foreach (var cls in doc.Descendants(Ns + "ClassResult"))
            {
                Assert.False(string.IsNullOrWhiteSpace(Text(cls, "Class", "Name")), name);
                foreach (var person in cls.Elements(Ns + "PersonResult"))
                {
                    var where = $"{name}: {Text(person, "Person", "Name", "Family")}";
                    Assert.NotNull(person.Descendants(Ns + "Given").FirstOrDefault());
                    Assert.NotNull(person.Descendants(Ns + "Family").FirstOrDefault());
                    var result = person.Elements(Ns + "Result").Last();
                    foreach (var tag in new[] { "Time", "Position", "Status", "StartTime", "FinishTime" })
                    {
                        // The element RouteGadget takes is the Result's own one (or there is none at all).
                        var own = result.Element(Ns + tag);
                        var first = result.Descendants(Ns + tag).FirstOrDefault();
                        if (own is not null || tag != "Time")
                            Assert.True(ReferenceEquals(own, first), $"{where}: <{tag}> of another element comes first");
                    }
                    foreach (var stamp in new[] { "StartTime", "FinishTime" })
                        if (Text(result, stamp) is { } iso)
                            Assert.True(iso.Length >= 19, $"{where}: {stamp} «{iso}»");
                    foreach (var split in result.Elements(Ns + "SplitTime"))
                    {
                        var attributes = split.Attributes().ToList();
                        Assert.True(attributes.Count == 0 || attributes is [{ Name.LocalName: "status" }], where);
                        Assert.True(attributes.Count == 0 || (string)attributes[0] is "Missing" or "Additional", where);
                        Assert.NotNull(Text(split, "ControlCode"));
                        if (attributes.Count == 0)
                            Assert.True(int.TryParse(Text(split, "Time"), out _), $"{where}: a split without a time");
                    }
                }
            }
        }

        // The relay as teams has no person for it; per leg it has one class each, a runner per team.
        var teams = await FileAsync("relay-resultlist.xml");
        Assert.Empty(teams.Descendants(Ns + "ClassResult").Where(c => Text(c, "Class", "Name") == "Е").Elements(Ns + "PersonResult"));
        var legs = await FileAsync("relay-legs.xml");
        Assert.Equal(["Е — етап 1", "Е — етап 2", "Е — етап 3"],
            legs.Descendants(Ns + "ClassResult").Select(c => Text(c, "Class", "Name")!));
        Assert.All(legs.Descendants(Ns + "ClassResult"), c => Assert.Equal(3, c.Elements(Ns + "PersonResult").Count()));
    }

    // RouteGadget's course import (courseparser.js): the root's «creator»; every control of the race needs a position
    // (Position, or MapPosition when the map is not georeferenced) — a bare one stops the import; every
    // ClassCourseAssignment needs a CourseName (a family alone stops it too), which then names a course of the file.
    [Fact]
    public async Task RouteGadget_ImportsTheCourseData()
    {
        var doc = await FileAsync("coursedata.xml");
        Assert.False(string.IsNullOrWhiteSpace((string?)doc.Root!.Attribute("creator")));
        var race = doc.Root!.Element(Ns + "RaceCourseData")!;
        foreach (var control in race.Elements(Ns + "Control"))
            Assert.True(control.Element(Ns + "Position") is not null || control.Element(Ns + "MapPosition") is not null,
                Text(control, "Id"));
        var courses = race.Elements(Ns + "Course").Select(c => (Text(c, "Name"), Text(c, "CourseFamily"))).ToHashSet();
        var assignments = race.Elements(Ns + "ClassCourseAssignment").ToList();
        Assert.NotEmpty(assignments);
        foreach (var a in assignments)
        {
            Assert.NotNull(Text(a, "CourseName"));
            Assert.Contains((Text(a, "CourseName"), Text(a, "CourseFamily")), courses);
        }
        // Every class of the day's results is found: a course of its name, or an assignment of its class.
        var start = await FileAsync("coursedata-startlist.xml");
        var mapped = assignments.Select(a => Text(a, "ClassName")).Concat(courses.Select(c => c.Item1)).ToHashSet();
        foreach (var cls in start.Descendants(Ns + "ClassStart").Select(c => Text(c, "Class", "Name")))
            Assert.Contains(cls, mapped);
    }

    // LiveResults Client (IofXmlV3Parser.cs): the club is Organisation/ShortName and nothing else; a relay member is shown
    // by Result/OverallResult — its Status and Time — so it must be the team after that leg (no OverallResult = not
    // started), in a class «група-етап».
    [Fact]
    public async Task LiveResults_ReadsTheClubAndEachRelayRunnerAsTheTeamAfterTheirLeg()
    {
        foreach (var name in ResultLists.Append("startlist.xml").Append("startlist-2days.xml").Append("relay-startlist.xml"))
            foreach (var org in (await FileAsync(name)).Descendants(Ns + "Organisation"))
                Assert.Equal(Text(org, "Name"), Text(org, "ShortName"));

        foreach (var name in new[] { "relay-resultlist.xml", "resultlist.xml" })
        {
            var doc = await FileAsync(name);
            var teams = doc.Descendants(Ns + "TeamResult")
                .Where(t => t.Elements(Ns + "TeamMemberResult").Any(m => Text(m, "Result", "Leg") != "1"))
                .ToList();
            Assert.NotEmpty(teams);
            var standings = new List<(int Leg, string Status, int? Time, int? Position)>();
            foreach (var team in teams)
            {
                var through = "OK";
                var total = 0;
                foreach (var result in team.Elements(Ns + "TeamMemberResult").Select(m => m.Element(Ns + "Result")!)
                             .OrderBy(r => int.Parse(Text(r, "Leg")!)))
                {
                    var own = Text(result, "Status")!;
                    if (through == "OK")
                        through = own;
                    total += int.TryParse(Text(result, "Time"), out var t) ? t : 0;
                    var overall = result.Element(Ns + "OverallResult");
                    Assert.NotNull(overall);
                    var where = $"{name}: {Text(team, "Name")} leg {Text(result, "Leg")}";
                    Assert.Equal(through, Text(overall, "Status"));
                    if (through == "OK")
                        Assert.Equal(total.ToString(), Text(overall, "Time"));
                    else
                        Assert.Null(Text(overall, "Position"));
                    standings.Add((int.Parse(Text(result, "Leg")!), through,
                        int.TryParse(Text(overall, "Time"), out var ot) ? ot : null,
                        int.TryParse(Text(overall, "Position"), out var op) ? op : null));
                }
            }
            // The place after a leg = 1 + the teams OK through it with a smaller total.
            foreach (var s in standings.Where(s => s.Status == "OK"))
                Assert.Equal(1 + standings.Count(o => o.Leg == s.Leg && o.Status == "OK" && o.Time < s.Time), s.Position);
        }
    }

    // MeOS's import (iof30interface.cpp): readOrganization keeps a club only with an Organisation/Id (an id it takes as the
    // club number below 2^28; a name starting with a letter or digit); readCourseData takes a control id starting with
    // S / F as a start / finish, else only a number above 0, and a course by family + name; TeamCourseAssignment by bib +
    // class, PersonCourseAssignment by bib; a team needs its Name.
    [Fact]
    public async Task MeOS_ImportsTheClubsCoursesAndTeams()
    {
        var ids = new Dictionary<(string?, string?), string?>();
        foreach (var name in ResultLists.Append("startlist.xml").Append("startlist-2days.xml").Append("relay-startlist.xml"))
        {
            var inFile = new Dictionary<string, (string?, string?)>();
            foreach (var org in (await FileAsync(name)).Descendants(Ns + "Organisation"))
            {
                var key = ((string?)org.Attribute("type"), Text(org, "Name"));
                var id = Text(org, "Id");
                Assert.True(int.TryParse(id, out var number) && number is > 0 and < 1 << 28, $"{name}: {key} id «{id}»");
                Assert.True(char.IsLetterOrDigit(key.Item2![0]), key.Item2);
                if (ids.TryGetValue(key, out var seen))
                    Assert.Equal(seen, id);                    // the same club, the same id in every file
                ids[key] = id;
                if (inFile.TryGetValue(id!, out var other))
                    Assert.Equal(other, key);                  // one id, one club within a file
                inFile[id!] = key;
            }
        }
        Assert.True(ids.Count >= 2);

        var data = (await FileAsync("coursedata.xml")).Root!.Element(Ns + "RaceCourseData")!;
        foreach (var control in data.Elements(Ns + "Control"))
        {
            var id = Text(control, "Id")!;
            var type = (string?)control.Attribute("type");
            Assert.True(type is "Start" ? id.StartsWith('S') : type is "Finish" ? id.StartsWith('F') : int.TryParse(id, out var n) && n > 0,
                $"control «{id}» ({type ?? "Control"})");
        }
        var courses = data.Elements(Ns + "Course").Select(c => (Text(c, "CourseFamily"), Text(c, "Name"))).ToHashSet();
        foreach (var a in data.Elements(Ns + "ClassCourseAssignment"))
            Assert.Contains((Text(a, "CourseFamily"), Text(a, "CourseName")), courses);

        var start = await FileAsync("coursedata-startlist.xml");
        var teamBibs = start.Descendants(Ns + "TeamStart")
            .Select(t => (Text(t.Parent, "Class", "Name"), Text(t, "BibNumber"))).ToHashSet();
        Assert.All(start.Descendants(Ns + "TeamStart"), t => Assert.False(string.IsNullOrWhiteSpace(Text(t, "Name"))));
        var teamAssignments = data.Elements(Ns + "TeamCourseAssignment").ToList();
        Assert.NotEmpty(teamAssignments);
        foreach (var a in teamAssignments)
        {
            Assert.Contains((Text(a, "ClassName"), Text(a, "BibNumber")), teamBibs);
            foreach (var member in a.Elements(Ns + "TeamMemberCourseAssignment"))
                Assert.Contains((Text(member, "CourseFamily"), Text(member, "CourseName")), courses);
        }
        var personBibs = start.Descendants(Ns + "PersonStart").Select(p => Text(p, "Start", "BibNumber")).ToHashSet();
        foreach (var a in data.Elements(Ns + "PersonCourseAssignment"))
            Assert.Contains(Text(a, "BibNumber"), personBibs);
    }

    [Fact]
    public async Task ConsumerFiles_AreValidAndWrittenForTheRealParsers()
    {
        var files = await Files.Value;
        var dir = Path.Combine(TestEnvironment.ResultsDir, "consumers");
        Directory.CreateDirectory(dir);
        foreach (var (name, bytes) in files)
        {
            Checks.IsIofXml(bytes);
            var root = XDocument.Load(new MemoryStream(bytes)).Root!;
            Assert.True(root.Elements().Count() > 1, $"{name} has only the event"); // built while another competition was open
            if (name.EndsWith("-ua.xml", StringComparison.Ordinal))
                Assert.Contains(root.Descendants(), e => e.Name.NamespaceName == IofExtensions.Namespace);
            await File.WriteAllBytesAsync(Path.Combine(dir, name), bytes);
        }
        _output.WriteLine($"{files.Count} files in {dir}");
    }
}
