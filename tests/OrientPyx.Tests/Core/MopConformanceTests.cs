using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.MeosApi;
using OrientPyx.BusinessLogic.Services.Mop;
using OrientPyx.DataAccess.Online;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// MOP 2.0 against a strict copy of MeOS's reference server (<see cref="MopReferenceServer"/>): the publisher posts
/// through the real uploader over HTTP, the receiver stores what MeOS's PHP stores and refuses anything MeOS never
/// writes, and after every send what a MOP site would show (classes in order, names, clubs, statuses, times, places with
/// ties, gaps, starts, splits, relay teams, totals) must be what OrientPyx shows. A large two-day competition goes
/// through the changes of a race day; the MeOS API's <c>difference</c> chain must leave a second receiver identical.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class MopConformanceTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();
    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);
    private static int Tenths(TimeSpan t) => (int)(t.Ticks / (TimeSpan.TicksPerSecond / 10));
    private const string CompetitionId = "4711";
    private const string Password = "meos";

    // ---- the receiver itself

    private static XDocument Doc(string root, string body, string attributes = "") => MopReferenceDatabase.Parse(Encoding.UTF8.GetBytes(
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<{root} xmlns=\"http://www.melin.nu/mop\"{attributes}>\n{body}</{root}>\n"));

    private const string Head =
        "<competition date=\"2026-06-06\" organizer=\"\" homepage=\"\" zerotime=\"10:00:00\">Кубок</competition>\n" +
        "<ctrl id=\"31\" offline=\"true\">31</ctrl>\n<ctrl id=\"32\" offline=\"true\">32</ctrl>\n" +
        "<cls id=\"5\" ord=\"1\" radio=\"31,32\">М21</cls>\n<org id=\"7\">Клуб</org>\n";

    [Fact]
    public void Receiver_StoresWhatMeosReferenceServerStores()
    {
        var db = new MopReferenceDatabase();
        db.Apply(Doc("MOPComplete", Head +
            "<cmp id=\"1\" card=\"501\"><base org=\"7\" cls=\"5\" stat=\"1\" st=\"360000\" rt=\"18000\" bib=\"1\">A</base><radio>31,6000;32,12000</radio><input it=\"0\" tstat=\"1\"/></cmp>\n" +
            "<cmp id=\"2\" card=\"502\"><base org=\"7\" cls=\"5\" stat=\"1\" st=\"360600\" rt=\"18000\">B</base><input it=\"0\" tstat=\"1\"/></cmp>\n" +
            "<cmp id=\"3\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"1\" st=\"361200\" rt=\"19500\">C</base><input it=\"0\" tstat=\"1\"/></cmp>\n" +
            "<cmp id=\"4\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"3\" st=\"361800\" rt=\"17000\">D</base><input it=\"0\" tstat=\"3\"/></cmp>\n"));
        db.CheckReferences();

        // Equal times share a place, the next one skips it; the gap is to the first; a status other than OK has none.
        var expected = new (int, int?, int?)[] { (1, 1, 0), (2, 1, 0), (3, 3, 1500), (4, null, null) };
        Assert.Equal(expected, db.Results(5).Select(l => (l.Id, l.Place, l.Gap)));

        // A competitor without <radio> keeps the splits it had, and without <input> its total (functions.php).
        db.Apply(Doc("MOPDiff", "<cmp id=\"1\" card=\"501\"><base org=\"7\" cls=\"5\" stat=\"5\" st=\"360000\" rt=\"18000\" bib=\"1\">A</base></cmp>\n"));
        Assert.Equal([(31, 6000), (32, 12000)], db.Radio[1]);
        Assert.Equal((5, 1), (db.Competitors[1].Base.Stat, db.Competitors[1].Tstat));
        // A delete takes the row and leaves the splits; a complete send clears everything.
        db.Apply(Doc("MOPDiff", "<cmp id=\"1\" delete=\"true\">\n</cmp>\n"));
        Assert.False(db.Competitors.ContainsKey(1));
        Assert.True(db.Radio.ContainsKey(1));
        db.Apply(Doc("MOPComplete", Head));
        Assert.Empty(db.Competitors);
        Assert.Empty(db.Radio);
        Assert.Equal("10:00:00", db.Competition!.ZeroTime);
    }

    [Theory]
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\" x=\"1\"><base org=\"0\" cls=\"5\" stat=\"1\" st=\"1\" rt=\"1\">A</base></cmp>\n")]  // unknown attribute
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"7\" st=\"1\" rt=\"1\">A</base></cmp>\n")]          // no such status
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"0\" st=\"1\" rt=\"10\">A</base></cmp>\n")]         // a time with no status
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"15\" st=\"1\" rt=\"0\">A</base></cmp>\n")]         // 15 without a time
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"1\" st=\"1\" rt=\"10\" bib=\"\">A</base></cmp>\n")] // an empty bib
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"3\" st=\"1\" rt=\"10\">A</base><input it=\"0\" tstat=\"1\"/></cmp>\n")] // total better than own
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"1\" st=\"-2\" rt=\"10\">A</base></cmp>\n")]        // st below -1
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"1\" st=\"1\" rt=\"10\">A</base><radio>31,0</radio></cmp>\n")] // a zero split
    [InlineData("MOPDiff", "<cmp id=\"1\" card=\"0\"><base org=\"0\" cls=\"5\" stat=\"1\" st=\"1\" rt=\"10\">A</base></cmp>\n<cls id=\"5\" ord=\"1\" radio=\"\">М21</cls>\n")] // out of order
    [InlineData("MOPDiff", "<cls id=\"5\" ord=\"1\">М21</cls>\n")]                                                                          // a class without radio
    [InlineData("MOPComplete", "<competition date=\"2026-06-06\" organizer=\"\" homepage=\"\" zerotime=\"10:00:00\">K</competition>\n<cmp id=\"1\" delete=\"true\">\n</cmp>\n")]
    [InlineData("MOPComplete", "<competition date=\"6.6.2026\" organizer=\"\" homepage=\"\" zerotime=\"10:00:00\">K</competition>\n")]
    [InlineData("MOPComplete", "<competition date=\"2026-06-06\" organizer=\"\" homepage=\"\" zerotime=\"9:00\">K</competition>\n")]
    [InlineData("MOPComplete", "<ctrl id=\"31\">31</ctrl>\n")]                                                                               // complete without competition
    public void Receiver_RefusesWhatMeosNeverWrites(string root, string body)
    {
        var db = new MopReferenceDatabase();
        Assert.Throws<MopProtocolException>(() => db.Apply(Doc(root, body)));
    }

    // ---- the transport

    [Fact]
    public async Task Uploader_ZipsASmallPart_WhenTheSendsFirstPartWentZipped()
    {
        var server = await MopReferenceServer.StartAsync(Password);
        await using var _ = server;
        using var uploader = new MopUploader();
        var small = MopXml.Document(false, ["<org id=\"1\">Клуб</org>\n"]);
        var plain = await uploader.PostAsync(new MopUploadRequest(server.Url(), CompetitionId, Password, small, Compress: true));
        var forced = await uploader.PostAsync(new MopUploadRequest(server.Url(), CompetitionId, Password, small, Compress: true) { ForceZip = true });
        var off = await uploader.PostAsync(new MopUploadRequest(server.Url(), CompetitionId, Password, small, Compress: false) { ForceZip = true });

        Assert.Equal((MopServerStatus.Ok, false), (plain.Status, plain.Compressed));
        Assert.Equal((MopServerStatus.Ok, true), (forced.Status, forced.Compressed));
        Assert.Equal((MopServerStatus.Ok, false), (off.Status, off.Compressed));
        Assert.Equal(["text/plain", "application/zip", "text/plain"], server.Posts.Select(p => p.ContentType));
        Assert.All(server.Posts, p => Assert.Equal(small.Replace("\n", "\r\n"), Encoding.UTF8.GetString(p.Document)));
        Assert.All(server.Posts, p => Assert.Matches(@"^OrientPyx/\d+\.\d+\.\d+ \(MeOS MOP 2\.0\)$", p.UserAgent));
    }

    private sealed class Recorder : IMopUploader
    {
        public List<MopUploadRequest> Requests { get; } = [];

        public Task<MopUploadAnswer> PostAsync(MopUploadRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var zipped = request.Compress && (request.ForceZip || Encoding.UTF8.GetByteCount(MopUploader.OnTheWire(request.Body)) > MopUploadRequest.CompressAbove);
            return Task.FromResult(new MopUploadAnswer(MopServerStatus.Ok, zipped, "<MOPStatus status=\"OK\"/>"));
        }
    }

    [Fact]
    public async Task Publisher_EveryPartOfASendIsZippedAsTheFirst()
    {
        // 65 elements and more: the last part is small, and still goes zipped after a zipped first part (MeOS forceZIP).
        var c = await SmallAsync();
        for (var i = 0; i < 49; i++)   // 16 + 49 = 65 elements: a last part of one competitor
            await c.AddRunnerAsync($"Додатковий {i}", "", $"{700 + i}", "М21", T(11, i));
        var recorder = new Recorder();
        var sent = await new MopPublisher(Editor, recorder).PublishAsync(new MopTarget("http://mop.example/", CompetitionId, Password, true), c.Day(1).Id, new MopOptions());
        Assert.Equal(2, sent.Posts);
        Assert.True(Encoding.UTF8.GetByteCount(recorder.Requests[1].Body) < MopUploadRequest.CompressAbove);
        Assert.Equal([(true, false), (true, true)], recorder.Requests.Select(r => (r.Compress, r.ForceZip)));

        // Compression off: nothing is forced.
        var plain = new Recorder();
        await new MopPublisher(Editor, plain).PublishAsync(new MopTarget("http://mop.example/", CompetitionId, Password, false), c.Day(1).Id, new MopOptions());
        Assert.All(plain.Requests, r => Assert.Equal((false, false), (r.Compress, r.ForceZip)));
    }

    [Fact]
    public async Task Publisher_RefusalsOfTheReferenceServer()
    {
        var c = await SmallAsync();
        var server = await MopReferenceServer.StartAsync(Password);
        await using var _ = server;
        using var uploader = new MopUploader();

        // update.php takes no zip: the part goes again as text and the rest of the run stays text.
        var publisher = new MopPublisher(Editor, uploader);
        var sent = await publisher.PublishAsync(new MopTarget(server.Url(zip: false), CompetitionId, Password, Compress: true), c.Day(1).Id, new MopOptions());
        Assert.True(sent.ZipRejected);
        Assert.Equal(["NOZIP", "OK"], server.Posts.Select(p => p.Status));
        Assert.Equal(["application/zip", "text/plain"], server.Posts.Select(p => p.ContentType));
        Assert.Equal(sent.Competitors, server.Database(4711).Competitors.Count);

        // A competition id PHP reads as 0 (MeOS sends letters and digits only) and a wrong password.
        var badId = await Assert.ThrowsAsync<MopServerException>(() => new MopPublisher(Editor, uploader)
            .PublishAsync(new MopTarget(server.Url(), "abc", Password, Compress: true), c.Day(1).Id, new MopOptions()));
        Assert.Equal(MopServerStatus.BadCompetition, badId.Status);
        var badPassword = await Assert.ThrowsAsync<MopServerException>(() => new MopPublisher(Editor, uploader)
            .PublishAsync(new MopTarget(server.Url(), CompetitionId, "wrong", Compress: true), c.Day(1).Id, new MopOptions()));
        Assert.Equal(MopServerStatus.BadPassword, badPassword.Status);
        Assert.Empty(server.Errors);
    }

    // Ten runners of М21 with clubs; one starts at 09:47:30, one has no start.
    private static async Task<CompetitionBuilder> SmallAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("mopref"), name: "MOP & <reference>");
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("М21", "S1 31 32 33 F1");
        var club = new Club { Name = "Клуб «Азимут» & <Ко>" };
        await Store.AddClubAsync(c.Folder, club);
        for (var i = 0; i < 10; i++)
        {
            TimeSpan? start = i == 0 ? T(9, 47, 30) : i == 9 ? null : T(10, i);
            await c.AddRunnerAsync($"Бігун {i} \"О'Ніл\"", $"{i + 1}", $"{500 + i}", "М21", start, p => p.ClubId = club.Id);
            if (start is { } s)
                await c.AddReadoutAsync(1, $"{500 + i}", "31 32 33", s, s + TimeSpan.FromSeconds(1500 + 10 * i));
        }
        await c.SelectAsync();
        return c;
    }

    // ---- zerotime and st

    [Fact]
    public async Task ZeroTime_IsTheHourOfTheEarliestStart_AndEveryStartStaysTheClockTime()
    {
        var c = await SmallAsync();
        var server = await MopReferenceServer.StartAsync(Password);
        await using var _ = server;
        using var uploader = new MopUploader();
        await new MopPublisher(Editor, uploader).PublishAsync(new MopTarget(server.Url(), CompetitionId, Password, true), c.Day(1).Id, new MopOptions());
        var db = server.Database(4711);

        // MeOS writes its zero time as «HH:mm:ss» and every st as tenths since 00:00 of the day — not since the zero
        // time — so a site shows a start as the clock time whatever the zero time is.
        Assert.Equal("09:00:00", db.Competition!.ZeroTime);
        var starts = db.Competitors.Values.ToDictionary(x => x.Base.Name, x => x.Base.St);
        Assert.Equal(Tenths(T(9, 47, 30)), starts["Бігун 0 \"О'Ніл\""]);
        Assert.Equal(Tenths(T(10, 3)), starts["Бігун 3 \"О'Ніл\""]);
        Assert.Equal(-1, starts["Бігун 9 \"О'Ніл\""]);
        Assert.All(starts.Values.Where(s => s >= 0), s => Assert.True(s >= Tenths(T(9, 0))));
        Assert.Equal("MOP & <reference>", db.Competition.Name);
        Assert.Equal("Клуб «Азимут» & <Ко>", db.Organisations.Values.Single());
    }

    // ---- a plugin's «unranked» is out of competition

    [Fact]
    public async Task UnrankedByAPlugin_GoesAsOutOfCompetition_AndTakesNoPlaceOnTheSite()
    {
        var catalog = Sp.GetRequiredService<IPluginCatalog>();
        var enabled = catalog.IsEnabled("weighted");
        await catalog.SetEnabledAsync("weighted", true);
        try
        {
            var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("mopunranked"), discipline: new DisciplineId("weighted.relay"));
            await c.AddControlsAsync(1, "31");
            await c.AddGroupAsync("W", "31", s => { s.LegCount = 2; s.MassStartTime = T(10, 0); });
            var man = await c.AddRunnerAsync("Man", "", "5011", "W", configure: p => p.BirthDate = new DateTimeOffset(1980, 5, 1, 0, 0, 0, TimeSpan.Zero));
            var woman = await c.AddRunnerAsync("Woman", "", "5012", "W", configure: p => p.BirthDate = new DateTimeOffset(1996, 5, 1, 0, 0, 0, TimeSpan.Zero));
            await c.AddRunnerAsync("NoGender-1", "", "5021", "W", configure: p => p.BirthDate = new DateTimeOffset(1990, 5, 1, 0, 0, 0, TimeSpan.Zero));
            await c.AddRunnerAsync("NoGender-2", "", "5022", "W", configure: p => p.BirthDate = new DateTimeOffset(1990, 5, 1, 0, 0, 0, TimeSpan.Zero));
            await c.AddRelayTeamAsync("W", 501, "Mixed", 1, ("Man", 1), ("Woman", 2));
            await c.AddRelayTeamAsync("W", 502, "Unknown", 1, ("NoGender-1", 1), ("NoGender-2", 2));
            await c.AddReadoutAsync(1, "5011", "31", null, T(10, 20));
            await c.AddReadoutAsync(1, "5012", "31", null, T(10, 45));
            await c.AddReadoutAsync(1, "5021", "31", null, T(10, 10));
            await c.AddReadoutAsync(1, "5022", "31", null, T(10, 20));
            await c.SelectAsync();
            await Editor.EnsurePluginFieldsAsync();
            await Editor.SetParticipantFieldAsync(man.Id, "gender", "Ч");
            await Editor.SetParticipantFieldAsync(woman.Id, "gender", "Ж");
            var protocol = await c.ProtocolDataAsync();
            var teams = protocol.Groups.Single().RelayTeams!;
            Assert.NotNull(teams.Single(t => t.Name == "Unknown").Result!.UnrankedReason);

            var server = await MopReferenceServer.StartAsync(Password);
            await using var _ = server;
            using var uploader = new MopUploader();
            await new MopPublisher(Editor, uploader).PublishAsync(new MopTarget(server.Url(), CompetitionId, Password, true), c.Day(1).Id, new MopOptions());
            var db = server.Database(4711);
            db.CheckReferences();

            var cls = db.Classes.Single().Key;
            var lines = db.TeamResults(cls).ToDictionary(l => l.Name);
            Assert.Equal(1, lines["Mixed"].Place);
            Assert.Null(lines.GetValueOrDefault("Unknown")?.Place);
            var legs = db.Competitors.Values.ToDictionary(x => x.Base.Name);
            Assert.Equal(15, legs["NoGender-1"].Base.Stat);   // an OK leg of an unranked team: no place, the time shown
            Assert.Equal(1, legs["Man"].Base.Stat);
            await AssertShowsWhatOrientPyxShowsAsync(c, 1, db, new Dictionary<string, TimeSpan?>(), "unranked");
        }
        finally
        {
            await catalog.SetEnabledAsync("weighted", enabled);
        }
    }

    // ---- a race day end to end

    private static readonly (string Name, string Course, string Missing)[] Individual =
    [
        ("М21Е", "31 32 33 34 35", "33"),
        ("Ж21Е", "31 33 35 36", "33"),
        ("М18 & <юніори>", "32 33 34 37", "33"),
        ("Ж16 \"Б\"", "34 35 34 36", "35"),
        ("Відкрита 'Open'", "31 32 33 38", "33"),
    ];

    private const string Relay = "Естафета 3×";
    private const int PerGroup = 64;

    private static readonly string[] Surnames =
        ["Шевченко", "О'Коннор", "Коваль & Син", "<Тест>", "\"Лапка\"", "Ярослава 🦊", "Zoë Ångström", "Ґудзь-Їжак", "Müller", "Тарас\tТаб"];

    private static readonly string[] ClubNames =
    [
        "КДЮСШ-3", "Клуб \"Азимут\" & <Ко>", "O'Ringen Team", "Спорт & Ко", "Ліга <Схід>", "Ґрунт", "Їжачок", "Zoë OK",
        "Азимут-Київ", "Club ✓ «Лис»", "Одеса-О", "Буковина",
    ];

    private static readonly string[] RegionNames = ["Одеська обл.", "Київ & область", "Львівська <обл>"];

    private static string Name(int g, int k) => $"{Surnames[k % Surnames.Length]} {g + 1}-{k:00}";
    private static string Chip(int g, int k) => $"{(g + 1) * 1000 + k}";
    private static TimeSpan StartOf(int g, int k) => g == 0 && k == 0 ? T(9, 47, 30) : T(10, 0) + TimeSpan.FromSeconds(60 * k + 15 * g);
    private static TimeSpan Run1(int g, int k) => g == 3 && k == 30 ? T(0, 50) : TimeSpan.FromSeconds(1500 + 17 * (k == 6 ? 5 : k) + 3 * g);
    private static TimeSpan Run2(int g, int k) => TimeSpan.FromSeconds(1800 + 3 * k + g);
    private static bool Unread1(int k) => k is >= 48 and <= 55;
    private static bool Unread2(int k) => k is >= 50 and <= 55;

    private sealed class RaceDay
    {
        public required CompetitionBuilder C { get; init; }
        public Dictionary<string, TimeSpan?> Starts1 { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, TimeSpan?> Starts2 { get; } = new(StringComparer.Ordinal);
        public List<Club> Clubs { get; } = [];
        public List<ControlPoint> Day1Controls { get; set; } = [];
        public int ReadoutOrder { get; set; } = 100_000;
    }

    private static FinishReadout Readout(RaceDay race, int day, string chip, string punches, TimeSpan? chipStart, TimeSpan finish,
        FinishStatus? manual = null)
    {
        var date = race.C.Date.AddDays(day - 1);
        var finishAt = date + finish;
        var startAt = chipStart is { } s ? date + s : finishAt.AddMinutes(-30);
        var codes = punches.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var leg = (finishAt - startAt) / (codes.Length + 1);
        var order = race.ReadoutOrder++;
        return new FinishReadout
        {
            EventDayId = race.C.Day(day).Id,
            Order = order,
            ChipNumber = chip,
            StartTime = chipStart is null ? null : startAt,
            FinishTime = finishAt,
            Punches = punches,
            PunchTimes = string.Join(',', codes.Select((code, i) => $"{code}@{(startAt + leg * (i + 1)).UtcTicks}")),
            ContentKey = $"{race.C.Summary.Identifier}-{chip}-{order}",
            ManualStatus = manual,
            CreatedAt = finishAt,
        };
    }

    private static string Without(string course, string control)
    {
        var codes = course.Split(' ').ToList();
        codes.Remove(control);
        return string.Join(' ', codes);
    }

    // Five individual groups of 64 (every status: OK with a tie, MP, DNF, DSQ, DNS, OVT, «П/К» OK and MP, not started,
    // no bib, no club / only a region / neither), a relay of ten teams of three on day 1 (MP leg, a leg still out, a team
    // «поза конкурсом»), three runners «без групи»; day 2 the same individual groups again. Names, clubs and classes carry
    // quotes, ampersands, angle brackets, apostrophes, a tab, an emoji and letters outside Latin-1.
    private static async Task<RaceDay> RaceDayAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("mopday"), dayCount: 2, name: "Кубок \"Одеси\" & <MOP>");
        var race = new RaceDay { C = c };
        race.Day1Controls = await c.AddControlsAsync(1, "S1", "31", "32", "33", "34", "35", "36", "37", "38", "F1");
        await c.AddControlsAsync(2, "S1", "31", "32", "33", "34", "35", "36", "37", "38", "F1");
        foreach (var name in ClubNames)
        {
            var club = new Club { Name = name };
            await Store.AddClubAsync(c.Folder, club);
            race.Clubs.Add(club);
        }
        var regions = new List<Region>();
        foreach (var name in RegionNames)
        {
            var region = new Region { Name = name };
            await Store.AddRegionAsync(c.Folder, region);
            regions.Add(region);
        }

        for (var g = 0; g < Individual.Length; g++)
            await c.AddGroupAsync(Individual[g].Name, $"S1 {Individual[g].Course} F1",
                g == 3 ? (Action<GroupDaySettings>)(s => s.TimeLimitSeconds = 2700) : null);
        await c.AddGroupAsync(Relay, "S1 31 32 33 F1", s =>
        {
            s.DisciplineOverride = DisciplineId.Relay;
            s.LegCount = 3;
            s.MassStartTime = T(11, 30);
        });

        var day1 = c.Day(1).Id;
        var readouts1 = new List<FinishReadout>();
        var readouts2 = new List<FinishReadout>();
        for (var g = 0; g < Individual.Length; g++)
        {
            var (group, course, missing) = Individual[g];
            for (var k = 0; k < PerGroup; k++)
            {
                var (gi, ki) = (g, k);
                var start = StartOf(g, k);
                var name = Name(g, k);
                race.Starts1[name] = start;
                race.Starts2[name] = start;
                await c.AddRunnerAsync(name, k == 63 ? "" : $"{g + 1}{k:00}", Chip(g, k), group, start,
                    p =>
                    {
                        p.ClubId = ki % 13 == 12 ? null : race.Clubs[(ki + gi) % race.Clubs.Count].Id;
                        p.RegionId = ki % 2 == 0 ? regions[ki % 3].Id : null;
                    },
                    d =>
                    {
                        d.OutOfCompetition = ki is 45 or 46;
                        if (d.EventDayId == day1)
                            d.ResultStatusOverride = ki switch { 43 => FinishStatus.Dsq, 44 => FinishStatus.Dns, _ => null };
                    });

                if (!Unread1(k) && k != 44)
                {
                    var punches = k is 40 or 41 or 46 ? Without(course, missing) : course;
                    readouts1.Add(Readout(race, 1, Chip(g, k), punches, start, start + Run1(g, k), k == 42 ? FinishStatus.Dnf : null));
                }
                if (!Unread2(k))
                    readouts2.Add(Readout(race, 2, Chip(g, k), k == 40 ? Without(course, missing) : course, start, start + Run2(g, k)));
            }
        }

        // The relay, day 1 only.
        for (var t = 0; t < 10; t++)
        {
            for (var leg = 1; leg <= 3; leg++)
                await c.AddRunnerAsync($"Етапник {t}.{leg}", "", $"9{t}{leg}", Relay, null, days: [1]);
            var team = await c.AddRelayTeamAsync(Relay, 100 + t, $"Команда {t} «Схід & Захід»", 1,
                ($"Етапник {t}.1", 1), ($"Етапник {t}.2", 2), ($"Етапник {t}.3", 3));
            team.ClubId = race.Clubs[t % race.Clubs.Count].Id;
            team.OutOfCompetition = t == 9;
            await Store.UpdateRelayTeamAsync(c.Folder, team);
            var f1 = T(11, 50) + TimeSpan.FromSeconds(15 * t);
            var f2 = f1 + T(0, 21) + TimeSpan.FromSeconds(7 * t);
            var f3 = f2 + T(0, 19) + TimeSpan.FromSeconds(3 * t % 10 * 13);
            readouts1.Add(Readout(race, 1, $"9{t}1", "31 32 33", null, f1));
            readouts1.Add(Readout(race, 1, $"9{t}2", t == 7 ? "31 33" : "31 32 33", null, f2));
            if (t != 8)
                readouts1.Add(Readout(race, 1, $"9{t}3", "31 32 33", null, f3));
        }

        // «Без групи»: on the day, never on a site.
        for (var i = 1; i <= 3; i++)
            await c.AddRunnerAsync($"Без групи {i}", "", $"800{i}", null, T(10, 30));
        readouts1.Add(Readout(race, 1, "8001", "31 32 33", T(10, 30), T(10, 55)));

        await Store.AddFinishReadoutsAsync(c.Folder, readouts1);
        await Store.AddFinishReadoutsAsync(c.Folder, readouts2);
        await c.SelectAsync(1);
        return race;
    }

    [Fact]
    public async Task RaceDay_TheReferenceServerShowsWhatOrientPyxShows_AfterEverySend()
    {
        var race = await RaceDayAsync();
        var c = race.C;
        var server = await MopReferenceServer.StartAsync(Password);
        await using var _ = server;
        using var uploader = new MopUploader();
        var publisher = new MopPublisher(Editor, uploader);
        var target = new MopTarget(server.Url(), CompetitionId, Password, Compress: true);
        var push = server.Database(4711);
        var api = new MopReferenceDatabase();
        var responder = Sp.GetRequiredService<MeosApiResponder>();
        string? next = null;

        async Task<MopPublishResult> SendAsync(int day, string phase, bool? expectComplete, bool previousDays = false)
        {
            await c.SelectAsync(day);
            var before = server.Posts.Count;
            var result = await publisher.PublishAsync(target, c.Day(day).Id,
                new MopOptions(IofOrganisationSource.Club, SplitsAfterReadout: true, PreviousDays: previousDays, DayLabel: "Day"));
            Assert.True(result.Sent, phase);
            if (expectComplete is { } complete)
                Assert.True(complete == result.Complete, $"{phase}: complete {result.Complete}");
            AssertOnTheWire(server.PostsFrom(before), result, phase);
            Assert.Empty(server.Errors);
            await AssertShowsWhatOrientPyxShowsAsync(c, day, push, day == 1 ? race.Starts1 : race.Starts2, phase);
            if (day == 1)
            {
                // The MeOS API's difference chain over the same data leaves an identical copy.
                var query = new Dictionary<string, string> { ["difference"] = next ?? "zero" };
                var answer = await responder.RespondAsync(query, MeosApiTexts.Default, CancellationToken.None);
                Assert.Equal(200, answer.StatusCode);
                var doc = MopReferenceDatabase.Parse(answer.Body);
                api.Apply(doc, api: true);
                next = (string?)doc.Root!.Attribute("nextdifference");
                Assert.Equal(push.Dump(), api.Dump());
            }
            return result;
        }

        // A. Everything: more than 64 elements, so several parts, the first one MOPComplete.
        var first = await SendAsync(1, "A: first send", expectComplete: true);
        Assert.True(first.Posts >= 6);
        Assert.True(push.Competitors.Count >= 350);

        // B. New read-outs; the winner of М21Е disqualified, an MP of Ж21Е given OK.
        await Store.AddFinishReadoutsAsync(c.Folder, Enumerable.Range(0, Individual.Length).SelectMany(g => Enumerable.Range(48, 4)
            .Select(k => Readout(race, 1, Chip(g, k), Individual[g].Course, StartOf(g, k), StartOf(g, k) + Run1(g, k)))).ToList());
        await c.UpdateLinkAsync(Name(0, 0), 1, d => d.ResultStatusOverride = FinishStatus.Dsq);
        await c.UpdateLinkAsync(Name(1, 40), 1, d => d.ResultStatusOverride = FinishStatus.Ok);
        var b = await SendAsync(1, "B: read-outs and corrections", expectComplete: false);
        Assert.True(b.Elements < 120);

        // C. A class renamed, a runner moved to another class, one deleted, a club changed, a club renamed, a start moved.
        var renamed = c.Groups[Individual[1].Name];
        renamed.Name = "Ж21Е — еліта & <A>";
        await Store.UpdateGroupAsync(c.Folder, renamed);
        await c.UpdateLinkAsync(Name(0, 10), 1, d => d.GroupId = c.Groups[Individual[4].Name].Id);
        await c.UpdateLinkAsync(Name(0, 10), 2, d => d.GroupId = c.Groups[Individual[4].Name].Id);
        await Store.DeleteParticipantAsync(c.Folder, c.Runners[Name(0, 11)].Id);
        var moved = c.Runners[Name(0, 12)];
        moved.ClubId = race.Clubs[11].Id == moved.ClubId ? race.Clubs[10].Id : race.Clubs[11].Id;
        await Store.UpdateParticipantAsync(c.Folder, moved);
        race.Clubs[3].Name = "Спорт & Ко (нова назва)";
        await Store.UpdateClubAsync(c.Folder, race.Clubs[3]);
        await c.UpdateLinkAsync(Name(2, 52), 1, d => d.StartTime = StartOf(2, 52) + T(0, 5));
        race.Starts1[Name(2, 52)] = StartOf(2, 52) + T(0, 5);
        var cBefore = server.Posts.Count;
        await SendAsync(1, "C: rename, move, delete, club, start", expectComplete: false);
        Assert.Contains(server.PostsFrom(cBefore), p => Encoding.UTF8.GetString(p.Document).Contains("delete=\"true\"", StringComparison.Ordinal));

        // D. A chip corrected so a read-out no longer belongs to the runner: the splits must go, and MOP cannot clear a
        // <radio> (a receiver keeps the old one) — everything again.
        await c.UpdateLinkAsync(Name(4, 20), 1, d => d.Chip = "77777");
        await SendAsync(1, "D: read-out gone", expectComplete: true);
        Assert.False(push.Radio.ContainsKey(push.Competitors.Single(x => x.Value.Base.Name == Name(4, 20)).Key));

        // D2. A control taken off: its MPs become OK and the places move.
        var disabled = race.Day1Controls.Single(p => p.Code == "33");
        disabled.IsDisabled = true;
        await Store.UpdateControlPointAsync(c.Folder, disabled);
        await SendAsync(1, "D2: control off", expectComplete: null);
        Assert.Contains(push.Competitors.Values, x => x.Base.Name == Name(0, 40) && x.Base.Stat == 1);

        // E. The day closed: whoever was not read did not start.
        var day1 = c.Day(1);
        day1.IsLocked = true;
        await Store.UpdateDayAsync(c.Folder, day1);
        await SendAsync(1, "E: day closed", expectComplete: false);
        Assert.Contains(push.Competitors.Values, x => x.Base.Stat == 20);

        // F. Day 2 with the days before: everything again, with the totals.
        await SendAsync(2, "F: day 2", expectComplete: true, previousDays: true);
        await AssertTotalsAsync(c, push, "F: day 2");

        // G. A late read-out on day 2 moves the totals.
        await Store.AddFinishReadoutsAsync(c.Folder, [Readout(race, 2, Chip(0, 50), Individual[0].Course, StartOf(0, 50), StartOf(0, 50) + T(0, 29))]);
        await SendAsync(2, "G: day 2 read-out", expectComplete: false, previousDays: true);
        await AssertTotalsAsync(c, push, "G: day 2 read-out");
    }

    // Every part of a send as MeOS posts it: one competition id and password, a User-Agent, every part zipped or none,
    // the document with CR LF line ends after MeOS's declaration, at most 64 elements, MOPComplete only first.
    private static void AssertOnTheWire(IReadOnlyList<MopReferenceServer.Post> posts, MopPublishResult result, string phase)
    {
        Assert.Equal(result.Posts, posts.Count);
        Assert.All(posts, p =>
        {
            Assert.Equal(("OK", CompetitionId, Password), (p.Status, p.Competition, p.Password));
            Assert.StartsWith("OrientPyx/", p.UserAgent);
            Assert.Equal(p.Zipped ? "application/zip" : "text/plain", p.ContentType);
            var text = Encoding.UTF8.GetString(p.Document);
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n\r\n\r\n<MOP", text);
            Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
            Assert.DoesNotContain("\r", text.Replace("\r\n", ""));
            Assert.InRange(p.Elements, 1, 64);
        });
        Assert.Single(posts.Select(p => p.ContentType).Distinct());
        Assert.Equal(result.Complete ? "MOPComplete" : "MOPDiff", posts[0].Root);
        Assert.All(posts.Skip(1), p => Assert.Equal("MOPDiff", p.Root));
        if (result.Complete)
            Assert.True(posts[0].Zipped, $"{phase}: a complete send over 1 KB goes zipped");
    }

    private static (int Stat, int Rt) Expected(FinishStatus status, bool unplaced, bool hasReadout, bool locked, TimeSpan? time)
    {
        var stat = status switch
        {
            FinishStatus.Ok => unplaced ? 15 : 1,
            FinishStatus.Mp => 3,
            FinishStatus.Dnf => 4,
            FinishStatus.Dsq => 5,
            FinishStatus.Ovt => 6,
            FinishStatus.Dns => 20,
            _ => !hasReadout && locked ? 20 : 0,
        };
        var rt = time is { } t && t > TimeSpan.Zero ? Tenths(t) : 0;
        if (stat == 0 && rt > 0)
            stat = 1;  // MeOS: a time without a status is a preliminary OK
        if (stat == 15 && rt == 0)
            stat = 0;
        return (stat, rt);
    }

    private static string Org(string club, string region) => club.Trim().Length > 0 ? club.Trim() : region.Trim();

    // What a MOP site shows of the day — the classes in OrientPyx's order, every runner with name, club, status, time, start,
    // bib and splits, places with ties and gaps to the first, relay teams with their members — equals the result protocol.
    private static async Task AssertShowsWhatOrientPyxShowsAsync(CompetitionBuilder c, int dayNumber, MopReferenceDatabase db,
        IReadOnlyDictionary<string, TimeSpan?> starts, string phase)
    {
        db.CheckReferences();
        var locked = (await Store.GetDaysAsync(c.Folder)).Single(d => d.Number == dayNumber).IsLocked;
        var data = await c.ProtocolDataAsync(dayNumber);
        var groups = data.Groups.OrderBy(g => g.Order).ToList();
        var classes = db.Classes.ToDictionary(x => x.Value.Name, x => x.Key, StringComparer.Ordinal);
        Assert.Equal(groups.Select(g => g.Name.Trim()), db.ClassOrder().Select(id => db.Classes[id].Name).Where(n => groups.Any(g => g.Name.Trim() == n)));
        var names = db.Competitors.GroupBy(x => x.Value.Base.Name).ToDictionary(x => x.Key, x => x.Single().Key, StringComparer.Ordinal);

        foreach (var g in groups)
        {
            Assert.True(classes.TryGetValue(g.Name.Trim(), out var cls), $"{phase}: no class «{g.Name}»");
            var mine = db.Competitors.Where(x => x.Value.Base.Cls == cls).Select(x => x.Value.Base.Name).Order(StringComparer.Ordinal).ToList();
            if (g.RelayTeams is null)
            {
                Assert.Equal(g.Rows.Select(r => r.FullName).Order(StringComparer.Ordinal), mine);
                var lines = db.Results(cls).ToDictionary(l => l.Id);
                var best = g.Rows.Where(r => r.Result.Place is not null).Select(r => r.Result.RankingTime!.Value).DefaultIfEmpty().Min();
                foreach (var row in g.Rows)
                {
                    var r = row.Result;
                    var id = names[row.FullName];
                    var cmp = db.Competitors[id];
                    var what = $"{phase}: {g.Name} / {row.FullName}";
                    TimeSpan? time = r.Status == FinishStatus.Ok ? r.RankingTime
                        : r.ActualStart is { } s && r.FinishTime is { } f ? f - s : null;
                    var (stat, rt) = Expected(r.Status, r.OutOfCompetition || r.UnrankedReason is not null, r.HasReadout, locked, time);
                    Assert.True((stat, rt) == (cmp.Base.Stat, cmp.Base.Rt), $"{what}: stat/rt {cmp.Base.Stat}/{cmp.Base.Rt}, OrientPyx {r.Status} {time} → {stat}/{rt}");
                    if (starts.TryGetValue(row.FullName, out var start))
                        Assert.True((start is { } st ? Tenths(st) : -1) == cmp.Base.St, $"{what}: st {cmp.Base.St}, start {start}");
                    Assert.True(Org(row.ClubName, row.RegionName) == db.OrgName(cmp.Base.Org), $"{what}: org «{db.OrgName(cmp.Base.Org)}»");
                    Assert.Equal(row.Number.Trim(), cmp.Base.Bib);
                    Assert.True(r.HasReadout == db.Radio.ContainsKey(id), $"{what}: splits {db.Radio.ContainsKey(id)}, read {r.HasReadout}");
                    var line = lines.GetValueOrDefault(id);
                    if (stat == 1)
                    {
                        Assert.True(r.Place == line!.Place, $"{what}: place {line.Place}, OrientPyx {r.Place}");
                        Assert.True(Tenths(r.RankingTime!.Value) - Tenths(best) == line.Gap, $"{what}: gap {line.Gap}");
                    }
                    else
                    {
                        Assert.Null(r.Place);
                        Assert.Null(line?.Place);
                    }
                }
                continue;
            }

            // A relay: the teams by their time and place, the members by leg, each leg with its own status and time.
            var teams = db.Teams.Where(x => x.Value.Cls == cls).ToDictionary(x => x.Value.Name, x => x.Key, StringComparer.Ordinal);
            Assert.Equal(g.RelayTeams.Select(t => t.Name.Trim()).Order(StringComparer.Ordinal), teams.Keys.Order(StringComparer.Ordinal));
            var teamLines = db.TeamResults(cls).ToDictionary(l => l.Id);
            var bestTeam = g.RelayTeams.Where(t => t.Result?.Place is not null).Select(t => t.Result!.Time!.Value).DefaultIfEmpty().Min();
            foreach (var team in g.RelayTeams)
            {
                var id = teams[team.Name.Trim()];
                var tm = db.Teams[id];
                var result = team.Result!;
                var what = $"{phase}: {g.Name} / {team.Name}";
                var anyRead = team.Legs.Any(l => l.Runner?.Result.HasReadout == true);
                var status = result.Status == FinishStatus.None && locked ? (anyRead ? FinishStatus.Dnf : FinishStatus.Dns) : result.Status;
                var (stat, rt) = Expected(status, result.OutOfCompetition || result.UnrankedReason is not null, anyRead, locked, result.Time);
                Assert.True((stat, rt) == (tm.Stat, tm.Rt), $"{what}: stat/rt {tm.Stat}/{tm.Rt}, OrientPyx {result.Status} {result.Time} → {stat}/{rt}");
                Assert.Equal(team.Number?.ToString() ?? "", tm.Bib);
                Assert.Equal(team.Legs.Select(l => l.Runner is { } runner ? names[runner.FullName] : 0), db.TeamMembers[id].Select(l => l.Single()));
                var line = teamLines.GetValueOrDefault(id);
                Assert.True(result.Place == line?.Place, $"{what}: place {line?.Place}, OrientPyx {result.Place}");
                if (result.Place is not null)
                    Assert.Equal(Tenths(result.Time!.Value) - Tenths(bestTeam), line!.Gap);

                foreach (var leg in team.Legs.Where(l => l.Runner is not null))
                {
                    var r = leg.Runner!.Result;
                    var cmp = db.Competitors[names[leg.Runner.FullName]];
                    var l = r.Leg!;
                    TimeSpan? time = l.Status == FinishStatus.Ok ? l.AdjustedTime ?? l.LegTime
                        : l.Start is { } s && (l.Finish ?? r.FinishTime) is { } f ? f - s : null;
                    var (legStat, legRt) = Expected(l.Status, result.OutOfCompetition || result.UnrankedReason is not null, r.HasReadout, locked, time);
                    Assert.True((legStat, legRt) == (cmp.Base.Stat, cmp.Base.Rt),
                        $"{what} leg {leg.Leg}: stat/rt {cmp.Base.Stat}/{cmp.Base.Rt}, OrientPyx {l.Status} {time} → {legStat}/{legRt}");
                    Assert.Equal(l.Start is { } ls ? Tenths(ls.TimeOfDay) : -1, cmp.Base.St);
                    if (leg.Leg > 1 && result.Legs.Where(x => x.Leg < leg.Leg).All(x => x.Status == FinishStatus.Ok))
                        Assert.Equal(Tenths(result.Legs.Single(x => x.Leg == leg.Leg - 1).Cumulative!.Value), cmp.It);
                }
            }
        }
        // Nobody «без групи» or of another day.
        Assert.Equal(groups.Sum(g => g.RelayTeams is null ? g.Rows.Count : g.RelayTeams.Sum(t => t.Legs.Count(l => l.Runner is not null))),
            db.Competitors.Count);
    }

    // The totals a site shows from <input> (its «Сума»): status and input + time, places with ties — the summary protocol
    // by time with every day required and no priority day.
    private static async Task AssertTotalsAsync(CompetitionBuilder c, MopReferenceDatabase db, string phase)
    {
        var summary = Sp.GetRequiredService<ISummaryProtocolBuilder>().RankGroups(await Editor.GetSummaryProtocolDataAsync(),
            new SummaryProtocolSettings { Mode = SummaryMode.ByTime, NoPriorityDay = true });
        var names = db.Competitors.ToDictionary(x => x.Value.Base.Name, x => x.Key, StringComparer.Ordinal);
        var checkedPlaces = 0;
        foreach (var group in summary.Where(g => g.GroupName != Relay))
        {
            if (db.Classes.Where(x => x.Value.Name == group.GroupName.Trim()).Select(x => (int?)x.Key).SingleOrDefault() is not { } cls)
                continue;
            var totals = db.Totals(cls).ToDictionary(l => l.Id);
            var best = group.Entries.Where(e => e.Place is not null).Select(e => e.TotalTime).DefaultIfEmpty().Min();
            foreach (var entry in group.Entries.Where(e => names.ContainsKey(e.Member.FullName)))
            {
                var line = totals.GetValueOrDefault(names[entry.Member.FullName]);
                var what = $"{phase}: {group.GroupName} / {entry.Member.FullName}";
                Assert.True(entry.Place == line?.Place, $"{what}: total place {line?.Place}, summary {entry.Place}");
                if (entry.Place is null)
                    continue;
                Assert.Equal(Tenths(entry.TotalTime), line!.Time);
                Assert.Equal(Tenths(entry.TotalTime) - Tenths(best), line.Gap);
                checkedPlaces++;
            }
        }
        Assert.True(checkedPlaces > 200, $"{phase}: {checkedPlaces} totals compared");
    }
}
