using System.Text;
using System.Xml.Linq;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Core;

/// <summary>
/// MOP 2.0 documents (MeOS «Resultat online»): the approved MOPComplete / MOPDiff files built from fixed data
/// (individual, relay, the second of two days), MeOS's status and time rules, and what the differ sends — the changes
/// only, a delete marker for a gone competitor / organisation, everything again when a class or a control is gone or
/// after a reset, the same changes again until committed, parts of 64 elements.
/// </summary>
public sealed class MopDocumentTests
{
    private static readonly XNamespace Ns = MopXml.Namespace;

    private readonly ITestOutputHelper _output;

    public MopDocumentTests(ITestOutputHelper output) => _output = output;

    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");
    private static TimeSpan T(int h, int m, int s = 0, int ms = 0) => new(0, h, m, s, ms);
    private static TimeSpan M(int m, int s = 0, int ms = 0) => new(0, 0, m, s, ms);

    // ---- fixed data

    private static readonly Guid Men = G(1), Women = G(2), Relay = G(3), NotToday = G(4);
    private static readonly Guid ClubA = G(11), ClubB = G(12), Kyiv = G(21), Odesa = G(22);

    private static MopRunnerData Runner(int id, string name, Guid group, Guid? club, Guid? region, string bib, string chip,
        FinishStatus status, bool readout, TimeSpan? start, TimeSpan? time, bool ooc = false,
        MopSplitData[]? splits = null, MopInputData? input = null) =>
        new(G(100 + id), name, group, club, region, bib, chip, status, ooc, readout, start, time, splits ?? [], input);

    // Two groups of one day: М21 runs 31 32 31 33 (31 twice), Ж21 runs 33 34 A5 (a code that is no number).
    private static MopExportData Individual(int dayNumber = 1, int dayCount = 1, bool locked = false,
        MopInputData? firstInput = null, MopInputData? secondInput = null) => new(
        new MopEventData("Кубок «Тест» & Co", "ОК \"Азимут\"", new DateOnly(2026, 6, 5 + dayNumber), dayNumber, dayCount, locked),
        ["S1", "31", "32", "33", "34", "A5", "F1"],
        Enumerable.Range(101, 8).Select(G).ToList(),
        [Men, Women, Relay, NotToday],
        new Dictionary<Guid, string> { [ClubA] = "КДЮСШ-3", [ClubB] = "Азимут & Co" },
        new Dictionary<Guid, string> { [Kyiv] = "м.Київ", [Odesa] = "Одеська" },
        [
            new MopClassData(Men, "М21", 1, 3.2m, [["31", "32", "31", "33"]]),
            new MopClassData(Women, "Ж21", 2, null, [["33", "34", "A5"]]),
        ],
        [
            Runner(1, "Шевченко Олена", Men, ClubA, Kyiv, "101", "501", FinishStatus.Ok, true, T(10, 0), M(25, 30, 470),
                splits: [new("31", 0, M(5)), new("32", 0, M(10, 0, 550)), new("31", 1, M(15)), new("33", 0, M(20))],
                input: firstInput),
            Runner(2, "Коваль Петро", Men, ClubB, Odesa, "102", "502", FinishStatus.Mp, true, T(10, 2), M(31),
                splits: [new("31", 0, M(6)), new("31", 1, M(20))], input: secondInput),
            Runner(3, "Бондар Іван", Men, null, Kyiv, "103", "", FinishStatus.None, false, T(10, 4), null),
            Runner(4, "Гнатюк Марія", Men, ClubA, Kyiv, "", "504", FinishStatus.Ok, true, T(10, 6), M(24), ooc: true),
            Runner(5, "Лисенко Ганна", Women, ClubA, null, "201", "601", FinishStatus.None, true, T(10, 10), M(40),
                splits: [new("33", 0, M(10)), new("A5", 0, M(30))]),
            Runner(6, "Без Групи", NotToday, ClubA, null, "301", "701", FinishStatus.Ok, true, T(10, 0), M(20)),
            Runner(7, "Мельник Ольга", Women, null, null, "202", "602", FinishStatus.Dns, false, T(10, 12), null),
        ],
        []);

    // A two-leg relay: «Перша» finished OK; «Друга» is still out after a mispunch on leg 1 and has no runner on leg 2;
    // a runner of the group on no team.
    private static MopExportData RelayDay() => new(
        new MopEventData("Естафета", "", new DateOnly(2026, 6, 6), 1, 1, false),
        ["S1", "31", "32", "33", "34", "F1"],
        Enumerable.Range(111, 4).Select(G).ToList(),
        [Relay],
        new Dictionary<Guid, string> { [ClubA] = "КДЮСШ-3" },
        new Dictionary<Guid, string> { [Odesa] = "Одеська" },
        [new MopClassData(Relay, "Е", 5, 2.5m, [["31", "32"], ["33", "34"]])],
        [
            Runner(11, "Бігун A", Relay, ClubA, null, "1.1", "511", FinishStatus.Ok, true, T(11, 0), M(20),
                splits: [new("31", 0, M(8)), new("32", 0, M(15))]),
            Runner(12, "Бігун B", Relay, ClubA, null, "1.2", "512", FinishStatus.Ok, true, T(11, 20), M(30),
                splits: [new("33", 0, M(12)), new("34", 0, M(25))], input: new MopInputData(M(20), MopStatus.OK)),
            Runner(13, "Бігун C", Relay, null, Odesa, "2.1", "521", FinishStatus.Mp, true, T(11, 0), M(22),
                splits: [new("31", 0, M(9))]),
            Runner(14, "Бігун D", Relay, null, Odesa, "", "531", FinishStatus.Ok, true, T(11, 5), M(21), ooc: true),
        ],
        [
            new MopTeamData(G(201), "Перша", Relay, ClubA, null, "1", FinishStatus.Ok, false, true, T(11, 0), M(50),
                [G(111), G(112)]),
            new MopTeamData(G(202), "Друга", Relay, null, Odesa, "2", FinishStatus.None, false, true, T(11, 0), null,
                [G(113), null]),
        ]);

    private static string Complete(MopExportData data, MopOptions? options = null) =>
        MopXml.Document(true, MopXml.Elements(MopBuilder.Build(data, options ?? new MopOptions())).Select(e => e.Xml));

    // ---- approved files

    [Fact]
    public void Individual_Complete_MatchesApprovedFile()
    {
        var xml = Complete(Individual());
        AssertGolden("mop-complete.xml", xml);

        var doc = XDocument.Parse(xml);
        Assert.Equal("MOPComplete", doc.Root!.Name.LocalName);
        Assert.Equal("10:00:00", (string?)doc.Root.Element(Ns + "competition")!.Attribute("zerotime"));
        // «Без групи» / a group not on the day is not sent; the others are.
        Assert.Equal(6, doc.Root.Elements(Ns + "cmp").Count());
        Assert.DoesNotContain(doc.Root.Elements(Ns + "cmp"), c => c.Element(Ns + "base")!.Value == "Без Групи");
    }

    [Fact]
    public void Relay_Complete_MatchesApprovedFile()
    {
        var xml = Complete(RelayDay());
        AssertGolden("mop-relay.xml", xml);

        var doc = XDocument.Parse(xml);
        Assert.Equal("31,32;33,34", (string?)doc.Root!.Element(Ns + "cls")!.Attribute("radio"));
        var second = doc.Root.Elements(Ns + "tm").Single(t => t.Element(Ns + "base")!.Value == "Друга");
        Assert.EndsWith(";0", second.Element(Ns + "r")!.Value); // nobody on leg 2
    }

    [Fact]
    public void SecondOfTwoDays_CarriesThePreviousDaysAndTheDayInTheName()
    {
        var data = Individual(dayNumber: 2, dayCount: 2, locked: true,
            firstInput: new MopInputData(M(25, 30, 470), MopStatus.OK),
            secondInput: new MopInputData(TimeSpan.Zero, MopStatus.DidNotStart));
        var xml = Complete(data, new MopOptions(PreviousDays: true, DayLabel: "День"));
        AssertGolden("mop-2days.xml", xml);

        var doc = XDocument.Parse(xml);
        Assert.Equal("Кубок «Тест» & Co — День 2", doc.Root!.Element(Ns + "competition")!.Value);
        Assert.Equal("2026-06-07", (string?)doc.Root.Element(Ns + "competition")!.Attribute("date"));
    }

    [Fact]
    public void Diff_MatchesApprovedFile()
    {
        var differ = new MopDiffer();
        differ.Commit(differ.Prepare(MopBuilder.Build(Individual(), new MopOptions())));

        // Бондар finishes; Коваль (the only runner of «Азимут & Co») and Мельник leave the day.
        var before = Individual();
        var runners = before.Runners
            .Where(r => r.Name is not ("Коваль Петро" or "Мельник Ольга"))
            .Select(r => r.Name == "Бондар Іван"
                ? r with { Status = FinishStatus.Ok, HasReadout = true, RunningTime = M(30), Splits = [new("31", 0, M(7))] }
                : r)
            .ToList();
        var package = differ.Prepare(MopBuilder.Build(before with { Runners = runners }, new MopOptions()));

        Assert.False(package.Complete);
        var xml = Assert.Single(package.Documents());
        AssertGolden("mop-diff.xml", xml);
        var doc = XDocument.Parse(xml);
        Assert.Equal("MOPDiff", doc.Root!.Name.LocalName);
        Assert.Equal(["org", "cmp", "cmp", "cmp"], doc.Root.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(3, doc.Root.Elements().Count(e => (string?)e.Attribute("delete") == "true"));
    }

    // ---- MeOS's rules

    [Fact]
    public void Statuses_FollowMeos()
    {
        var doc = MopBuilder.Build(Individual(), new MopOptions());
        MopBase Of(string name) => doc.Competitors.Single(c => c.Base.Name == name).Base;

        Assert.Equal((MopStatus.OK, false, 15304), (Of("Шевченко Олена").Status, Of("Шевченко Олена").Preliminary,
            Of("Шевченко Олена").RunningTime));                                  // 25:30.47 → 15304 tenths (cut)
        Assert.Equal(MopStatus.MissingPunch, Of("Коваль Петро").Status);
        Assert.Equal((MopStatus.Unknown, 0), (Of("Бондар Іван").Status, Of("Бондар Іван").RunningTime)); // not read yet
        Assert.Equal(MopStatus.OutOfCompetition, Of("Гнатюк Марія").Status);
        Assert.Equal((MopStatus.OK, true), (Of("Лисенко Ганна").Status, Of("Лисенко Ганна").Preliminary)); // a time, no status
        Assert.Equal(MopStatus.DidNotStart, Of("Мельник Ольга").Status);
        Assert.Equal(360000, Of("Шевченко Олена").Start);                        // 10:00:00 in tenths since midnight

        // A closed day: an unread runner did not start.
        var closed = MopBuilder.Build(Individual(locked: true), new MopOptions());
        Assert.Equal(MopStatus.DidNotStart, closed.Competitors.Single(c => c.Base.Name == "Бондар Іван").Base.Status);
    }

    [Fact]
    public void Splits_RepeatedControlGetsItsOwnId_AndOptionOffSendsNone()
    {
        var doc = MopBuilder.Build(Individual(), new MopOptions());
        var olena = doc.Competitors.Single(c => c.Base.Name == "Шевченко Олена");
        Assert.Equal([(31, 3000), (32, 6005), (100031, 9000), (33, 12000)], olena.Radio.Select(r => (r.Control, r.Time)));
        Assert.Equal(["31-1", "31-2"], doc.Controls.Where(c => c.Id % 100000 == 31).Select(c => c.Name));
        Assert.Equal([31, 32, 100031, 33], doc.Classes.Single(c => c.Name == "М21").Radio.Single());
        Assert.Contains(doc.Controls, c => c.Name == "A5" && c.Id >= MopIds.HashedControlFloor);

        var off = MopBuilder.Build(Individual(), new MopOptions(SplitsAfterReadout: false));
        Assert.All(off.Competitors, c => Assert.Empty(c.Radio));
    }

    [Fact]
    public void Organisation_IsTheClubOrTheRegion_ByTheOption()
    {
        var byClub = MopBuilder.Build(Individual(), new MopOptions(IofOrganisationSource.Club));
        var byRegion = MopBuilder.Build(Individual(), new MopOptions(IofOrganisationSource.Region));
        string Org(MopDocument d, string name) =>
            d.Organisations.Single(o => o.Id == d.Competitors.Single(c => c.Base.Name == name).Base.Organisation).Name;

        Assert.Equal("КДЮСШ-3", Org(byClub, "Шевченко Олена"));
        Assert.Equal("м.Київ", Org(byClub, "Бондар Іван"));      // no club → the region
        Assert.Equal("м.Київ", Org(byRegion, "Шевченко Олена"));
        Assert.Equal("КДЮСШ-3", Org(byRegion, "Лисенко Ганна")); // no region → the club
        Assert.Equal(0, byClub.Competitors.Single(c => c.Base.Name == "Мельник Ольга").Base.Organisation);
        Assert.DoesNotContain(byRegion.Organisations, o => o.Name == "Азимут & Co"); // only the ones used
    }

    [Fact]
    public void Input_CombinesWithTheOwnStatusAsMeos()
    {
        var doc = MopBuilder.Build(Individual(dayNumber: 2, dayCount: 2,
            firstInput: new MopInputData(M(25), MopStatus.OK),
            secondInput: new MopInputData(TimeSpan.Zero, MopStatus.DidNotStart)), new MopOptions());
        MopCompetitor Of(string name) => doc.Competitors.Single(c => c.Base.Name == name);

        Assert.Equal((15000, MopStatus.OK), (Of("Шевченко Олена").InputTime, Of("Шевченко Олена").InputStatus));
        Assert.Equal(MopStatus.DidNotStart, Of("Коваль Петро").InputStatus);   // the worse: DNS before, MP today
        Assert.Equal(MopStatus.Unknown, Of("Бондар Іван").InputStatus);        // OK before, still out today
        Assert.Equal(MopStatus.MissingPunch, MopBuilder.Build(Individual(), new MopOptions())
            .Competitors.Single(c => c.Base.Name == "Коваль Петро").InputStatus); // no input: the own status
    }

    [Fact]
    public void Ids_DoNotDependOnWhoIsOnTheDay()
    {
        var all = MopBuilder.Build(Individual(), new MopOptions());
        var some = MopBuilder.Build(Individual() with { Runners = Individual().Runners.Take(1).ToList() }, new MopOptions());
        Assert.Equal(all.Competitors.Single(c => c.Base.Name == "Шевченко Олена").Id, Assert.Single(some.Competitors).Id);
        Assert.Equal(MopIds.Assign(Individual().ParticipantIds)[G(101)], Assert.Single(some.Competitors).Id);
    }

    [Fact]
    public void Xml_EscapesAsMeos()
    {
        var xml = MopXml.Element(new MopOrganisation(7, "A&B <\"x\">\r\nC"));
        Assert.Equal("<org id=\"7\">A&amp;B &lt;&quot;x&quot;&gt;&#13;&#10;C</org>\n", xml);
        Assert.Equal("<cmp id=\"5\" delete=\"true\">\n</cmp>\n", MopXml.Delete(new MopKey(MopKind.Competitor, 5)));
    }

    // ---- the differ

    [Fact]
    public void Differ_SendsWholeFirst_ThenOnlyChanges_AndNothingWhenUnchanged()
    {
        var differ = new MopDiffer();
        var document = MopBuilder.Build(Individual(), new MopOptions());
        var first = differ.Prepare(document);
        Assert.True(first.Complete);
        differ.Commit(first);

        Assert.True(differ.Prepare(document).IsEmpty);

        var changed = MopBuilder.Build(Individual() with
        {
            Runners = Individual().Runners.Select(r => r.Name == "Мельник Ольга" ? r with { Bib = "999" } : r).ToList()
        }, new MopOptions());
        var diff = differ.Prepare(changed);
        Assert.False(diff.Complete);
        Assert.Contains("bib=\"999\"", Assert.Single(diff.Elements));
    }

    [Fact]
    public void Differ_ResendsTheSameUntilCommitted()
    {
        var differ = new MopDiffer();
        differ.Commit(differ.Prepare(MopBuilder.Build(Individual(), new MopOptions())));
        var changed = MopBuilder.Build(Individual() with
        {
            Runners = Individual().Runners.Where(r => r.Name != "Мельник Ольга").ToList()
        }, new MopOptions());

        var once = differ.Prepare(changed);
        var again = differ.Prepare(changed);               // the server did not say OK: the same changes again
        Assert.Equal(once.Elements, again.Elements);
        differ.Commit(again);
        Assert.True(differ.Prepare(changed).IsEmpty);
    }

    [Fact]
    public void Differ_GoneClassOrControl_AndReset_SendEverythingAgain()
    {
        var differ = new MopDiffer();
        differ.Commit(differ.Prepare(MopBuilder.Build(Individual(), new MopOptions())));

        // Ж21 now runs without A5: that control is gone.
        var lessControls = Individual() with
        {
            Classes = Individual().Classes.Select(c => c.Name == "Ж21" ? c with { LegControls = [["33", "34"]] } : c).ToList(),
            Runners = Individual().Runners.Select(r => r with { Splits = r.Splits.Where(s => s.Code != "A5").ToList() }).ToList()
        };
        Assert.True(differ.Prepare(MopBuilder.Build(lessControls, new MopOptions())).Complete);

        var noWomen = Individual() with { Classes = Individual().Classes.Where(c => c.Name != "Ж21").ToList() };
        Assert.True(differ.Prepare(MopBuilder.Build(noWomen, new MopOptions())).Complete);

        differ.Reset();
        Assert.True(differ.Prepare(MopBuilder.Build(Individual(), new MopOptions())).Complete);
    }

    [Fact]
    public void Package_IsCutIntoPartsOf64_FirstWholeThenDiffs()
    {
        var many = Individual() with
        {
            ParticipantIds = Enumerable.Range(1000, 140).Select(G).ToList(),
            Runners = Enumerable.Range(0, 140).Select(i => new MopRunnerData(G(1000 + i), $"Бігун {i}", Men, ClubA, null,
                $"{i}", "", FinishStatus.None, false, false, T(10, 0), null, [])).ToList()
        };
        var package = new MopDiffer().Prepare(MopBuilder.Build(many, new MopOptions()));
        var documents = package.Documents();

        Assert.Equal((package.Elements.Count + 63) / 64, documents.Count);
        Assert.Equal(["MOPComplete", "MOPDiff", "MOPDiff"], documents.Select(d => XDocument.Parse(d).Root!.Name.LocalName));
        Assert.Equal(package.Elements.Count, documents.Sum(d => XDocument.Parse(d).Root!.Elements().Count()));
        Assert.All(documents, d => Assert.True(XDocument.Parse(d).Root!.Elements().Count() <= 64));
    }

    // The approved file in the source tree; a missing one is written there (approve it by keeping it), a mismatch
    // writes <name>.actual.xml into the run's results folder.
    private void AssertGolden(string name, string actual)
    {
        var golden = Path.Combine(TestEnvironment.RepoRoot, "tests", "OrientPyx.Tests", "Golden", name);
        var bytes = new UTF8Encoding(false).GetBytes(actual);
        if (!File.Exists(golden))
        {
            File.WriteAllBytes(golden, bytes);
            _output.WriteLine($"no approved {name} yet — written to {golden}");
            return;
        }
        var expected = File.ReadAllText(golden, Encoding.UTF8).Replace("\r\n", "\n");
        if (expected == actual)
            return;
        Directory.CreateDirectory(TestEnvironment.ResultsDir);
        var actualPath = Path.Combine(TestEnvironment.ResultsDir, Path.ChangeExtension(name, ".actual.xml"));
        File.WriteAllBytes(actualPath, bytes);
        Assert.Fail($"{name} differs from {golden} — actual written to {actualPath}");
    }
}
