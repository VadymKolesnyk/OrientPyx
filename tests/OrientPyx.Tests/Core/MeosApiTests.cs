using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Network;
using OrientPyx.BusinessLogic.Services.MeosApi;
using OrientPyx.BusinessLogic.Services.Mop;
using OrientPyx.DataAccess.MeosApi;
using OrientPyx.DataAccess.Network;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «API для табло» — the MeOS-style API (MeOS <c>restserver.cpp</c>) on a real port over a test competition: the index,
/// IOF XML results / start list (valid against IOF.xsd, filtered by MOP class id), the MOP parts, the status, the
/// <c>difference</c> chain (whole, nothing, a change, the same id again), the cache, GET only, the password, another
/// competition / day by parameter, and the controller that never serves on a network station.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class MeosApiTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();
    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    // М21 on S1 31 32 33 F1: A runs clean, B misses 32, C is not read yet; Ж21: D, not read.
    private static async Task<CompetitionBuilder> CompetitionAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("meosapi"), name: "API тест");
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("М21", "S1 31 32 33 F1");
        await c.AddGroupAsync("Ж21", "S1 31 33 F1");
        var club = new Club { Name = "КДЮСШ-3" };
        await Store.AddClubAsync(c.Folder, club);
        await c.AddRunnerAsync("Бігун A", "1", "501", "М21", T(10, 0), p => p.ClubId = club.Id);
        await c.AddRunnerAsync("Бігун B", "2", "502", "М21", T(10, 5));
        await c.AddRunnerAsync("Бігун C", "3", "503", "М21", T(10, 10));
        await c.AddRunnerAsync("Бігунка D", "4", "504", "Ж21", T(10, 15));
        await c.AddReadoutAsync(1, "501", "31 32 33", T(10, 0), T(10, 30));
        await c.AddReadoutAsync(1, "502", "31 33", T(10, 5), T(10, 40));
        await c.SelectAsync();
        return c;
    }

    private sealed class Api(MeosApiHttpServer server) : IAsyncDisposable
    {
        public MeosApiHttpServer Server { get; } = server;
        public HttpClient Http { get; } = new() { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}/") };

        public static async Task<Api> StartAsync(string password = "")
        {
            var server = new MeosApiHttpServer(Sp.GetRequiredService<MeosApiResponder>());
            await server.StartAsync(new MeosApiServerOptions(0, LanAccess: false, password, () => MeosApiTexts.Default));
            Assert.Equal(MeosApiServerState.Running, server.State);
            return new Api(server);
        }

        public Task<HttpResponseMessage> GetAsync(string query) => Http.GetAsync("meos" + query);

        public async Task<byte[]> BytesAsync(string query)
        {
            using var response = await GetAsync(query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/xml", response.Content.Headers.ContentType!.MediaType);
            return await response.Content.ReadAsByteArrayAsync();
        }

        public async Task<XElement> MopAsync(string query)
        {
            var root = XDocument.Parse(Encoding.UTF8.GetString(await BytesAsync(query))).Root!;
            Assert.Equal(MopXml.Namespace, root.Name.NamespaceName);
            return root;
        }

        public async Task<(HttpStatusCode Status, string Text)> TextAsync(string query, HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, "meos" + query);
            using var response = await Http.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Server.StopAsync();
        }
    }

    private static XNamespace Ns => MopXml.Namespace;

    [Fact]
    public async Task Routes_AnswerAsMeosDoes()
    {
        var c = await CompetitionAsync();
        await using var api = await Api.StartAsync();

        using (var index = await api.GetAsync(string.Empty))
        {
            Assert.Equal(HttpStatusCode.OK, index.StatusCode);
            Assert.Equal("text/html", index.Content.Headers.ContentType!.MediaType);
            Assert.Equal("*", Assert.Single(index.Headers.GetValues("Access-Control-Allow-Origin")));
            var html = await index.Content.ReadAsStringAsync();
            Assert.Contains("API тест", html);
            Assert.Contains("?get=iofresult", html);
            Assert.Contains("difference=zero", html);
        }

        var results = await api.BytesAsync("?get=iofresult");
        Checks.IsIofXml(results);
        Assert.Contains("<Family>Бігун</Family>", Encoding.UTF8.GetString(results));
        Assert.Contains("xmlns:ua=", Encoding.UTF8.GetString(results)); // the additional data, as the page writes it
        Checks.IsIofXml(await api.BytesAsync("?get=iofstart"));

        var classes = (await api.MopAsync("?get=class")).Elements(Ns + "cls").ToList();
        Assert.Equal(["Ж21", "М21"], classes.Select(e => e.Value).Order());
        var m21 = classes.Single(e => e.Value == "М21").Attribute("id")!.Value;
        Assert.Equal("31,32,33", classes.Single(e => e.Value == "М21").Attribute("radio")!.Value);

        // A class filter by the MOP class id, in the IOF lists too.
        var m21Results = Encoding.UTF8.GetString(await api.BytesAsync("?get=iofresult&class=" + m21));
        Checks.IsIofXml(Encoding.UTF8.GetBytes(m21Results));
        Assert.Contains("<Family>Бігун</Family>", m21Results);
        Assert.DoesNotContain("Бігунка", m21Results);

        var competitors = (await api.MopAsync("?get=competitor")).Elements(Ns + "cmp").ToList();
        Assert.Equal(4, competitors.Count);
        var a = competitors.Single(e => e.Element(Ns + "base")!.Value == "Бігун A");
        Assert.Equal(("501", "1", "18000"), (a.Attribute("card")!.Value, a.Element(Ns + "base")!.Attribute("stat")!.Value,
            a.Element(Ns + "base")!.Attribute("rt")!.Value));
        Assert.Equal("31,4500;32,9000;33,13500", a.Element(Ns + "radio")!.Value);
        Assert.Equal(3, (await api.MopAsync($"?get=competitor&class={m21}")).Elements(Ns + "cmp").Count());
        Assert.Empty((await api.MopAsync("?get=team")).Elements());
        Assert.Equal("КДЮСШ-3", Assert.Single((await api.MopAsync("?get=organization")).Elements(Ns + "org")).Value);
        Assert.Equal(["31", "32", "33"], (await api.MopAsync("?get=control")).Elements(Ns + "control").Select(e => e.Value));
        Assert.Equal("API тест", Assert.Single((await api.MopAsync("?get=competition")).Elements(Ns + "competition")).Value);

        var status = Assert.Single((await api.MopAsync("?get=status")).Elements(Ns + "status"));
        Assert.Equal((c.Summary.Identifier, "0"), (status.Attribute("eventNameId")!.Value, status.Attribute("onDatabase")!.Value));
        Assert.NotEqual("0", status.Attribute("eventId")!.Value);

        // Another competition / day by parameter; unknown ones refused.
        Assert.Equal(4, (await api.MopAsync($"?get=competitor&event={c.Summary.Identifier}&day=1")).Elements(Ns + "cmp").Count());
        Assert.Equal(HttpStatusCode.NotFound, (await api.TextAsync("?get=competitor&event=t_no_such_event")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await api.TextAsync("?get=competitor&day=9")).Status);

        // MeOS's own refusals; GET only; /meos and / only.
        Assert.StartsWith("Error (MeOS): Unknown command 'nothing'", (await api.TextAsync("?get=nothing")).Text);
        Assert.StartsWith("Error (MeOS): Unknown request", (await api.TextAsync("?what=1")).Text);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await api.TextAsync("?get=status", HttpMethod.Post)).Status);
        using (var other = await api.Http.GetAsync("other?get=status"))
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        using (var root = await api.Http.GetAsync("?get=status"))
            Assert.Equal(HttpStatusCode.OK, root.StatusCode);
    }

    [Fact]
    public async Task Difference_WholeThenOnlyTheChanges_AndAnswersAreCachedUntilAWrite()
    {
        var c = await CompetitionAsync();
        await using var api = await Api.StartAsync();

        var complete = await api.MopAsync("?difference=zero");
        Assert.Equal("MOPComplete", complete.Name.LocalName);
        Assert.Equal(4, complete.Elements(Ns + "cmp").Count());
        var first = complete.Attribute("nextdifference")!.Value;

        // Nothing changed: an empty MOPDiff with the same next id.
        var nothing = await api.MopAsync("?difference=" + first);
        Assert.Equal(("MOPDiff", first), (nothing.Name.LocalName, nothing.Attribute("nextdifference")!.Value));
        Assert.Empty(nothing.Elements());

        // Cached until a write: the same bytes (createTime included) twice.
        var before = await api.BytesAsync("?get=iofresult");
        Assert.Equal(before, await api.BytesAsync("?get=iofresult"));

        await c.AddReadoutAsync(1, "503", "31 32 33", T(10, 10), T(10, 50));

        Assert.NotEqual(before, await api.BytesAsync("?get=iofresult"));
        var diffBody = await api.BytesAsync("?difference=" + first);
        var diff = XDocument.Parse(Encoding.UTF8.GetString(diffBody)).Root!;
        Assert.Equal("MOPDiff", diff.Name.LocalName);
        var changed = Assert.Single(diff.Elements());
        Assert.Equal(("cmp", "Бігун C", "1"), (changed.Name.LocalName, changed.Element(Ns + "base")!.Value,
            changed.Element(Ns + "base")!.Attribute("stat")!.Value));
        var next = diff.Attribute("nextdifference")!.Value;
        Assert.NotEqual(first, next);

        // The same id again repeats its answer; the next one has nothing new; an unknown one is refused.
        Assert.Equal(diffBody, await api.BytesAsync("?difference=" + first));
        Assert.Empty((await api.MopAsync("?difference=" + next)).Elements());
        Assert.StartsWith("Error (MeOS): Unknown difference state", (await api.TextAsync("?difference=7")).Text);
    }

    [Fact]
    public async Task Password_IsAskedOnlyWhenSet()
    {
        await CompetitionAsync();
        await using var open = await Api.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await open.TextAsync("?get=status")).Status);

        await using var api = await Api.StartAsync(password: "табло1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.TextAsync("?get=status")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.TextAsync("?get=status&pwd=wrong")).Status);
        Assert.Equal(HttpStatusCode.OK, (await api.TextAsync("?get=status&pwd=" + Uri.EscapeDataString("табло1"))).Status);
        using var request = new HttpRequestMessage(HttpMethod.Get, "meos?get=status");
        request.Headers.TryAddWithoutValidation("pwd", "tablo");
        using (var wrongHeader = await api.Http.SendAsync(request))
            Assert.Equal(HttpStatusCode.Unauthorized, wrongHeader.StatusCode);
        await using var ascii = await Api.StartAsync(password: "tablo");
        using var good = new HttpRequestMessage(HttpMethod.Get, "meos?get=status");
        good.Headers.Add("pwd", "tablo");
        using (var withHeader = await ascii.Http.SendAsync(good))
            Assert.Equal(HttpStatusCode.OK, withHeader.StatusCode);
    }

    // ---- get=result and lookup=competitor (stage 4b)

    private static async Task<(string Cls, Dictionary<string, string> Ids, string Org)> IdsAsync(Api api, string className)
    {
        var cls = (await api.MopAsync("?get=class")).Elements(Ns + "cls").Single(e => e.Value == className).Attribute("id")!.Value;
        var ids = (await api.MopAsync("?get=competitor")).Elements(Ns + "cmp")
            .ToDictionary(e => e.Element(Ns + "base")!.Value, e => e.Attribute("id")!.Value);
        var org = (await api.MopAsync("?get=organization")).Elements(Ns + "org").FirstOrDefault()?.Attribute("id")!.Value ?? "0";
        return (cls, ids, org);
    }

    private static async Task<string> XmlAsync(Api api, string query) => Encoding.UTF8.GetString(await api.BytesAsync(query));

    [Fact]
    public async Task Result_Individual_AsMeosWritesIt()
    {
        await CompetitionAsync();
        await using var api = await Api.StartAsync();
        var (m21, ids, org) = await IdsAsync(api, "М21");

        // Byte for byte as MeOS's xmlbuffer writes it: A placed, B (MP) without a place, the unread C left out.
        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n\n<MOPComplete xmlns=\"http://www.melin.nu/mop\">\n" +
            "<results type=\"classindividual\" to=\"Finish\">\n" +
            $"<person cls=\"{m21}\" stat=\"1\" st=\"360000\" rt=\"18000\" place=\"1\">\n<name id=\"{ids["Бігун A"]}\">Бігун A</name>\n" +
            $"<org id=\"{org}\">КДЮСШ-3</org>\n</person>\n" +
            $"<person cls=\"{m21}\" stat=\"3\" st=\"363000\" rt=\"21000\">\n<name id=\"{ids["Бігун B"]}\">Бігун B</name>\n</person>\n" +
            "</results>\n</MOPComplete>\n",
            await XmlAsync(api, "?get=result&class=" + m21));

        // Every class, the not-finished ones with «allrunners», the limit, preliminary results off.
        Assert.Equal(2, (await api.MopAsync("?get=result")).Descendants(Ns + "person").Count());
        var all = (await api.MopAsync("?get=result&allrunners")).Descendants(Ns + "person").ToList();
        Assert.Equal(4, all.Count);
        Assert.Equal(("0", "366000"), (all.Single(p => p.Element(Ns + "name")!.Value == "Бігун C").Attribute("stat")!.Value,
            all.Single(p => p.Element(Ns + "name")!.Value == "Бігун C").Attribute("st")!.Value));
        Assert.Equal(["Бігун A"], (await api.MopAsync($"?get=result&class={m21}&limit=1")).Descendants(Ns + "name").Select(e => e.Value));
        Assert.Equal(2, (await api.MopAsync("?get=result&preliminary=false")).Descendants(Ns + "person").Count());
        var legwise = Assert.Single((await api.MopAsync("?get=result&type=LegIndividual")).Elements(Ns + "results"));
        Assert.Equal("legindividual", legwise.Attribute("type")!.Value);

        // MeOS's refusals, and its parameters OrientPyx has no data for.
        async Task Refused(string query, string text)
        {
            var (status, body) = await api.TextAsync(query);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.StartsWith("Error (MeOS): Error: " + text, body);
        }
        await Refused("?get=result&limit=0", "Invalid limit: 0");
        await Refused("?get=result&type=Fastest", "Unknown type: Fastest");
        await Refused("?get=result&leg=0", "Invalid leg: 0");
        await Refused("?get=result&to=32", "Not supported by OrientPyx: to=32");
        await Refused("?get=result&from=31", "Not supported by OrientPyx: from=31");
        await Refused("?get=result&module=rogaining", "Not supported by OrientPyx: module=rogaining");
        await Refused("?get=result&total=true", "Not supported by OrientPyx: total=true");
        await Refused("?get=result&type=GlobalIndividual", "Not supported by OrientPyx: type=GlobalIndividual");
        await Refused("?lookup=dbcompetitor&card=501", "Not supported by OrientPyx: lookup=dbcompetitor");

        using var index = await api.GetAsync(string.Empty);
        var html = await index.Content.ReadAsStringAsync();
        Assert.Contains("?get=result", html);
        Assert.Contains("lookup=competitor&amp;card=", html);
        Assert.Contains("lookup=dbcompetitor", html); // the list of what is not supported
    }

    [Fact]
    public async Task Lookup_Competitor_WithSplitsAndTheirAnalysis()
    {
        await CompetitionAsync();
        await using var api = await Api.StartAsync();
        var (m21, ids, org) = await IdsAsync(api, "М21");

        // A: clean, the best everywhere (31 at 7:30, 32 at 15:00, 33 at 22:30).
        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n\n<Competitors xmlns=\"http://www.melin.nu/mop\">\n" +
            $"<Competitor id=\"{ids["Бігун A"]}\">\n<Name>Бігун A</Name>\n<ExternalId></ExternalId>\n<Club id=\"{org}\">КДЮСШ-3</Club>\n" +
            $"<Class id=\"{m21}\">М21</Class>\n<Card>501</Card>\n<Status code=\"1\">OK</Status>\n<Start>10:00:00</Start>\n" +
            "<Finish>10:30:00</Finish>\n<RunningTime>30:00</RunningTime>\n<Place>1</Place>\n<TimeAfter>–</TimeAfter>\n<Splits>\n" +
            "<Control number=\"1\">\n<Name>31</Name>\n<Time>7:30</Time>\n<Analysis lost=\"\" behind=\"\" mistake=\"\" leg=\"1\" total=\"1\"/>\n</Control>\n" +
            "<Control number=\"2\">\n<Name>32</Name>\n<Time>15:00</Time>\n<Analysis lost=\"\" behind=\"\" mistake=\"\" leg=\"1\" total=\"1\"/>\n</Control>\n" +
            "<Control number=\"3\">\n<Name>33</Name>\n<Time>22:30</Time>\n<Analysis lost=\"\" behind=\"\" mistake=\"\" leg=\"1\" total=\"1\"/>\n</Control>\n" +
            "</Splits>\n</Competitor>\n</Competitors>\n",
            await XmlAsync(api, "?lookup=competitor&card=501"));

        // B by name: MP, no place, 5:00 behind A; 31 at 11:40 (4:10 lost), 32 missed, 33 with no leg or total to compare.
        var b = Assert.Single((await api.MopAsync("?lookup=competitor&name=" + Uri.EscapeDataString("бігун b"))).Elements(Ns + "Competitor"));
        Assert.Equal((ids["Бігун B"], "3", "MP", "", "5:00"), (b.Attribute("id")!.Value, b.Element(Ns + "Status")!.Attribute("code")!.Value,
            b.Element(Ns + "Status")!.Value, b.Element(Ns + "Place")!.Value, b.Element(Ns + "TimeAfter")!.Value));
        Assert.Equal(("0", true), (b.Element(Ns + "Club")!.Attribute("id")!.Value, b.Element(Ns + "Club")!.IsEmpty)); // no club: <Club id="0"/>
        var controls = b.Element(Ns + "Splits")!.Elements(Ns + "Control").ToList();
        Assert.Equal(["11:40", null, "23:20"], controls.Select(c => c.Element(Ns + "Time")?.Value));
        string Analysis(XElement control) => string.Join(" ", control.Element(Ns + "Analysis")!.Attributes().Select(a => $"{a.Name}={a.Value}"));
        Assert.Equal("lost=4:10 behind=4:10 mistake= leg=2 total=2", Analysis(controls[0]));
        Assert.Null(controls[1].Element(Ns + "Analysis"));
        Assert.Equal("lost= behind= mistake= leg= total=", Analysis(controls[2]));

        // C: not read — no finish, no splits; by id and by bib; misses and a club that is not theirs find nobody.
        var c = Assert.Single((await api.MopAsync("?lookup=competitor&id=" + ids["Бігун C"])).Elements(Ns + "Competitor"));
        Assert.Equal(("0", "–", "10:10:00"), (c.Element(Ns + "Status")!.Attribute("code")!.Value, c.Element(Ns + "Status")!.Value, c.Element(Ns + "Start")!.Value));
        Assert.Null(c.Element(Ns + "Finish"));
        Assert.Null(c.Element(Ns + "Splits"));
        Assert.Equal("Бігунка D", Assert.Single((await api.MopAsync("?lookup=competitor&bib=4")).Elements(Ns + "Competitor")).Element(Ns + "Name")!.Value);
        Assert.Empty((await api.MopAsync("?lookup=competitor&card=999")).Elements());
        Assert.Empty((await api.MopAsync("?lookup=competitor&name=" + Uri.EscapeDataString("Бігун A") + "&club=Other")).Elements());
        Assert.Equal(2, (await api.MopAsync("?lookup=competitor&card=501&id=" + ids["Бігун B"])).Elements().Count());
        Assert.StartsWith("Error (MeOS): Unknown command 'nobody'", (await api.TextAsync("?lookup=nobody")).Text);
    }

    [Fact]
    public async Task Result_Relay_TeamsWithTheLegRunner_AndLegPlaces()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("meosapirelay"), discipline: DisciplineId.Relay, name: "API естафета");
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Е", "31 32 33", s => { s.LegCount = 2; s.MassStartTime = T(11, 0); });
        await c.AddRunnerAsync("Бігун A", "", "601", "Е");
        await c.AddRunnerAsync("Бігун B", "", "602", "Е");
        await c.AddRunnerAsync("Бігун C", "", "603", "Е");
        await c.AddRunnerAsync("Бігун D", "", "604", "Е");
        await c.AddRelayTeamAsync("Е", 101, "Перша", 1, ("Бігун A", 1), ("Бігун B", 2));
        await c.AddRelayTeamAsync("Е", 102, "Друга", 1, ("Бігун C", 1), ("Бігун D", 2));
        await c.AddReadoutAsync(1, "601", "31 32 33", null, T(11, 30));
        await c.AddReadoutAsync(1, "602", "31 32 33", null, T(12, 0));
        await c.AddReadoutAsync(1, "603", "31 32 33", null, T(11, 40));
        await c.SelectAsync();
        await using var api = await Api.StartAsync();
        var (cls, ids, _) = await IdsAsync(api, "Е");
        var teamId = (await api.MopAsync("?get=team")).Elements(Ns + "tm").Single(t => t.Element(Ns + "base")!.Value == "Перша").Attribute("id")!.Value;

        // A relay class: team results, the runner of the last leg under the team; the team still running is left out.
        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n\n<MOPComplete xmlns=\"http://www.melin.nu/mop\">\n" +
            "<results type=\"classteam\" leg=\"Last\" to=\"Finish\">\n" +
            $"<team cls=\"{cls}\" stat=\"1\" rt=\"36000\" place=\"1\">\n<name id=\"{teamId}\">Перша</name>\n" +
            $"<person cls=\"{cls}\" leg=\"2\" stat=\"1\" st=\"414000\" rt=\"18000\">\n<name id=\"{ids["Бігун B"]}\">Бігун B</name>\n</person>\n" +
            "</team>\n</results>\n</MOPComplete>\n",
            await XmlAsync(api, "?get=result"));

        var leg1 = Assert.Single((await api.MopAsync("?get=result&leg=1")).Elements(Ns + "results"));
        Assert.Equal("1", leg1.Attribute("leg")!.Value);
        Assert.Equal(["Бігун A"], leg1.Descendants(Ns + "person").Select(p => p.Element(Ns + "name")!.Value));
        Assert.Empty((await api.MopAsync("?get=result&leg=3")).Descendants(Ns + "team"));

        // Each runner on their own: the place on the leg, with the team and the leg.
        string Line(XElement p) => $"{p.Element(Ns + "name")!.Value}:{p.Attribute("leg")!.Value}:{p.Attribute("place")?.Value}:{p.Attribute("team")!.Value == teamId}";
        Assert.Equal(["Бігун A:1:1:True", "Бігун B:2:1:True", "Бігун C:1:2:False"],
            (await api.MopAsync("?get=result&type=ClassIndividual")).Descendants(Ns + "person").Select(Line));
        Assert.Equal(["Бігун A:1:1:True", "Бігун C:1:2:False", "Бігун B:2:1:True"],
            (await api.MopAsync("?get=result&type=LegIndividual")).Descendants(Ns + "person").Select(Line));

        var b = Assert.Single((await api.MopAsync("?lookup=competitor&card=602")).Elements(Ns + "Competitor"));
        Assert.Equal(("Перша", teamId, "2", "1", "12:00:00", "30:00"), (b.Element(Ns + "Team")!.Value, b.Element(Ns + "Team")!.Attribute("id")!.Value,
            b.Element(Ns + "Leg")!.Value, b.Element(Ns + "Place")!.Value, b.Element(Ns + "Finish")!.Value, b.Element(Ns + "RunningTime")!.Value));
    }

    private sealed class FakeMode : IWorkspaceMode
    {
        public WorkspaceRole Role { get; private set; } = WorkspaceRole.Local;
        public string SelfOrigin => "local";
        public StationInfo? Station => null;
        public HostInfo? Host => null;
        public event EventHandler? Changed;

        public void Switch(WorkspaceRole role)
        {
            Role = role;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(50);
        Assert.True(condition(), what);
    }

    [Fact]
    public async Task Controller_ServesBySettings_AndNeverOnAStation()
    {
        await CompetitionAsync();
        var appSettings = Sp.GetRequiredService<IAppSettingsService>();
        var mode = new FakeMode();
        await using var server = new MeosApiHttpServer(Sp.GetRequiredService<MeosApiResponder>());
        var controller = new MeosApiController(server, appSettings, mode,
            Sp.GetRequiredService<ILocalizationService>(), Sp.GetRequiredService<IActivityLog>());
        var port = LocalPortBinder.FirstFree(IPAddress.Loopback, 42090, 200) ?? throw new InvalidOperationException("no free port");
        try
        {
            await controller.StartAsync();
            Assert.Equal(MeosApiControllerState.Off, controller.State); // off by default

            await controller.ApplyAsync(new MeosApiSettings { Enabled = true, Port = port, LanAccess = false });
            Assert.True((await appSettings.GetMeosApiSettingsAsync()).Enabled);
            Assert.Equal((MeosApiControllerState.Running, port), (controller.State, controller.Port));
            Assert.Equal($"http://127.0.0.1:{port}/meos", Assert.Single(controller.Urls));
            using var http = new HttpClient();
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://127.0.0.1:{port}/meos?get=status")).StatusCode);
            await WaitUntilAsync(() => controller.RecentRequests.Any(r => r.Query == "get=status"), "the request is logged");

            mode.Switch(WorkspaceRole.Station);
            await WaitUntilAsync(() => server.State == MeosApiServerState.Off, "a station stops the API");
            Assert.Equal(MeosApiControllerState.Station, controller.State);
            await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"http://127.0.0.1:{port}/meos?get=status"));

            mode.Switch(WorkspaceRole.Host);
            await WaitUntilAsync(() => server.State == MeosApiServerState.Running, "the host serves again");

            await controller.ApplyAsync(new MeosApiSettings { Enabled = false, Port = port });
            Assert.Equal((MeosApiControllerState.Off, MeosApiServerState.Off), (controller.State, server.State));
        }
        finally
        {
            await controller.ApplyAsync(new MeosApiSettings()); // leave this computer's settings as they were: off
        }
    }
}
