using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;
using OrientPyx.DataAccess.Online;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// MOP 2.0 output end to end: the day's data the editor gathers (results, starts, splits, relay legs with the team before
/// them, the previous days), the HTTP POST (headers, zip, the server's answers, failures) and the publisher's run over a
/// fake server — whole first, then changes, the same changes again after a refusal, NOZIP, BADCMP.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class MopOutputTests
{
    private static readonly XNamespace Ns = MopXml.Namespace;

    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();
    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    // ---- the editor's data

    // М21 on S1 31 32 33 F1: A runs clean 10:00–10:30 (chip start), B misses 32, C is not read yet; D has no group.
    private static async Task<CompetitionBuilder> IndividualAsync(int days = 1)
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("mop"), dayCount: days, name: "MOP тест");
        for (var d = 1; d <= days; d++)
            await c.AddControlsAsync(d, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("М21", "S1 31 32 33 F1");
        var club = new Club { Name = "КДЮСШ-3" };
        await Store.AddClubAsync(c.Folder, club);
        await c.AddRunnerAsync("Бігун A", "1", "501", "М21", T(10, 0), p => p.ClubId = club.Id);
        await c.AddRunnerAsync("Бігун B", "2", "502", "М21", T(10, 5));
        await c.AddRunnerAsync("Бігун C", "3", "503", "М21", T(10, 10));
        await c.AddRunnerAsync("Бігун D", "4", "504", null, T(10, 15));
        await c.AddReadoutAsync(1, "501", "31 32 33", T(10, 0), T(10, 30));
        await c.AddReadoutAsync(1, "502", "31 33", T(10, 5), T(10, 40));
        await c.SelectAsync();
        return c;
    }

    private static async Task<MopDocument> DocumentAsync(CompetitionBuilder c, int day = 1, bool previousDays = false) =>
        MopBuilder.Build(await Editor.GetMopExportDataAsync(c.Day(day).Id, previousDays), new MopOptions(PreviousDays: previousDays));

    [Fact]
    public async Task EditorData_Individual_ResultsStartsAndSplits()
    {
        var c = await IndividualAsync();
        var doc = await DocumentAsync(c);
        MopCompetitor Of(string name) => doc.Competitors.Single(x => x.Base.Name == name);

        Assert.Equal(3, doc.Competitors.Count);                                  // D («без групи») is not sent
        var a = Of("Бігун A");
        Assert.Equal((MopStatus.OK, 360000, 18000, 501), (a.Base.Status, a.Base.Start, a.Base.RunningTime, a.Card));
        Assert.Equal([(31, 4500), (32, 9000), (33, 13500)], a.Radio.Select(r => (r.Control, r.Time)));
        Assert.Equal("КДЮСШ-3", doc.Organisations.Single(o => o.Id == a.Base.Organisation).Name);
        Assert.Equal(MopStatus.MissingPunch, Of("Бігун B").Base.Status);
        Assert.Equal((MopStatus.Unknown, 366000, 0), (Of("Бігун C").Base.Status, Of("Бігун C").Base.Start, Of("Бігун C").Base.RunningTime));
        Assert.Equal([31, 32, 33], Assert.Single(Assert.Single(doc.Classes).Radio));
        Assert.Equal(3000, doc.Classes[0].Length);
        Assert.Equal(["31", "32", "33"], doc.Controls.Select(x => x.Name));
        Assert.Equal(("MOP тест", "10:00:00"), (doc.Competition.Name, doc.Competition.ZeroTime));
    }

    [Fact]
    public async Task EditorData_Relay_LegRunnerCarriesTheTeamBeforeTheLeg()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("moprelay"), discipline: DisciplineId.Relay, name: "MOP естафета");
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Е", "31 32 33", s => { s.LegCount = 2; s.MassStartTime = T(11, 0); });
        await c.AddRunnerAsync("Бігун A", "", "601", "Е");
        await c.AddRunnerAsync("Бігун B", "", "602", "Е");
        await c.AddRelayTeamAsync("Е", 101, "Перша", 1, ("Бігун A", 1), ("Бігун B", 2));
        // No chip start: each leg starts at the previous finish (leg 1 at the mass start); punches spread over 30 min.
        await c.AddReadoutAsync(1, "601", "31 32 33", null, T(11, 30));
        await c.AddReadoutAsync(1, "602", "31 32 33", null, T(12, 0));
        await c.SelectAsync();

        var doc = await DocumentAsync(c);
        var a = doc.Competitors.Single(x => x.Base.Name == "Бігун A");
        var b = doc.Competitors.Single(x => x.Base.Name == "Бігун B");
        Assert.Equal((396000, 18000, 0, MopStatus.OK), (a.Base.Start, a.Base.RunningTime, a.InputTime, a.InputStatus));
        Assert.Equal((414000, 18000, 18000, MopStatus.OK), (b.Base.Start, b.Base.RunningTime, b.InputTime, b.InputStatus));
        Assert.Equal([4500, 9000, 13500], b.Radio.Select(r => r.Time));          // splits from the leg start

        var team = Assert.Single(doc.Teams);
        Assert.Equal([a.Id, b.Id], team.Legs);
        Assert.Equal((MopStatus.OK, 396000, 36000, "101", "Перша"),
            (team.Base.Status, team.Base.Start, team.Base.RunningTime, team.Base.Bib, team.Base.Name));
        Assert.Equal(2, Assert.Single(doc.Classes).Radio.Count);
    }

    [Fact]
    public async Task EditorData_PreviousDays_SumTheEarlierDaysOnlyWhenAsked()
    {
        var c = await IndividualAsync(days: 2);
        await c.AddReadoutAsync(2, "501", "31 32 33", T(10, 0), T(10, 25));
        await c.SelectAsync(2);

        var without = await DocumentAsync(c, day: 2);
        Assert.All(without.Competitors, x => Assert.Equal(0, x.InputTime));

        var with = await DocumentAsync(c, day: 2, previousDays: true);
        MopCompetitor Of(string name) => with.Competitors.Single(x => x.Base.Name == name);
        Assert.Equal((18000, MopStatus.OK), (Of("Бігун A").InputTime, Of("Бігун A").InputStatus)); // day 1: 30:00
        Assert.Equal(MopStatus.MissingPunch, Of("Бігун B").InputStatus);         // MP on day 1, unread today
        Assert.Equal(MopStatus.DidNotStart, Of("Бігун C").InputStatus);          // nothing read on day 1
    }

    // ---- the publisher over a fake server

    private sealed class FakeServer : IMopUploader
    {
        public Queue<MopServerStatus> Answers { get; } = new();
        public List<MopUploadRequest> Requests { get; } = [];

        public Task<MopUploadAnswer> PostAsync(MopUploadRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var status = Answers.TryDequeue(out var s) ? s : MopServerStatus.Ok;
            return Task.FromResult(new MopUploadAnswer(status, request.Compress, $"<MOPStatus status=\"{status}\"/>"));
        }
    }

    private static readonly MopTarget Target = new("https://mop.example/meos", "12345", "pwd", Compress: true);

    [Fact]
    public async Task Publisher_WholeFirst_ThenChanges_SameChangesAgainAfterARefusal()
    {
        var c = await IndividualAsync();
        var server = new FakeServer();
        var publisher = new MopPublisher(Editor, server);
        var day = c.Day(1).Id;

        var first = await publisher.PublishAsync(Target, day, new MopOptions());
        Assert.Equal((true, true, 1), (first.Sent, first.Complete, first.Posts));
        Assert.Equal("MOPComplete", XDocument.Parse(server.Requests[^1].Body).Root!.Name.LocalName);
        Assert.Equal(("12345", "pwd", true), (server.Requests[^1].CompetitionId, server.Requests[^1].Password, server.Requests[^1].Compress));

        Assert.False((await publisher.PublishAsync(Target, day, new MopOptions())).Sent);  // nothing changed

        await c.AddReadoutAsync(1, "503", "31 32 33", T(10, 10), T(10, 50));
        server.Answers.Enqueue(MopServerStatus.BadPassword);
        var refused = await Assert.ThrowsAsync<MopServerException>(() => publisher.PublishAsync(Target, day, new MopOptions()));
        Assert.Equal(MopServerStatus.BadPassword, refused.Status);
        var refusedBody = server.Requests[^1].Body;

        var again = await publisher.PublishAsync(Target, day, new MopOptions());
        Assert.Equal((true, false, 1), (again.Sent, again.Complete, again.Elements));
        Assert.Equal(refusedBody, server.Requests[^1].Body);                      // the same diff once more
        var diff = XDocument.Parse(server.Requests[^1].Body).Root!;
        Assert.Equal("MOPDiff", diff.Name.LocalName);
        Assert.Equal("Бігун C", diff.Element(Ns + "cmp")!.Element(Ns + "base")!.Value);
        Assert.False((await publisher.PublishAsync(Target, day, new MopOptions())).Sent);
    }

    [Fact]
    public async Task Publisher_NoZip_SendsThePartAgainUncompressed_BadCompetition_SendsEverythingNext()
    {
        var c = await IndividualAsync();
        var server = new FakeServer();
        var publisher = new MopPublisher(Editor, server);
        var day = c.Day(1).Id;

        server.Answers.Enqueue(MopServerStatus.NoZip);
        var result = await publisher.PublishAsync(Target, day, new MopOptions());
        Assert.True(result.ZipRejected);
        Assert.Equal([true, false], server.Requests.Select(r => r.Compress));
        Assert.Equal(server.Requests[0].Body, server.Requests[1].Body);

        await c.AddReadoutAsync(1, "503", "31 32 33", T(10, 10), T(10, 50));
        server.Answers.Enqueue(MopServerStatus.BadCompetition);
        Assert.Equal(MopServerStatus.BadCompetition,
            (await Assert.ThrowsAsync<MopServerException>(() => publisher.PublishAsync(Target, day, new MopOptions()))).Status);
        Assert.False(server.Requests[^1].Compress);                               // compression stays off for the run

        var next = await publisher.PublishAsync(Target, day, new MopOptions());
        Assert.True(next.Complete);                                              // after BADCMP: everything again

        publisher.SendAllAgain();
        await c.AddReadoutAsync(1, "502", "31 32 33", T(10, 5), T(10, 45));
        Assert.True((await publisher.PublishAsync(Target, day, new MopOptions())).Complete);
    }

    // ---- the HTTP POST

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, byte[] Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request, request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken)));
            return await answer(request);
        }
    }

    private static Handler Answering(HttpStatusCode code, string body) =>
        new(_ => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) }));

    private const string Ok = "<?xml version=\"1.0\"?>\n<MOPStatus status=\"OK\"></MOPStatus>";

    private static string Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : "<none>";

    [Fact]
    public async Task Uploader_PostsTextWithTheHeaders()
    {
        var handler = Answering(HttpStatusCode.OK, Ok);
        using var uploader = new MopUploader(new HttpClient(handler));
        var body = MopXml.Document(true, ["<org id=\"1\">Клуб</org>\n"]);

        var answer = await uploader.PostAsync(new MopUploadRequest("https://mop.example/meos", " ab 12-x", "secret", body, Compress: true));

        Assert.Equal((MopServerStatus.Ok, false), (answer.Status, answer.Compressed));
        var (request, sent) = Assert.Single(handler.Seen);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(("ab12", "secret"), (Header(request, "competition"), Header(request, "pwd")));
        Assert.Equal("text/plain", request.Content!.Headers.ContentType!.MediaType);
        // MeOS posts the file it wrote in text mode: every line ends in CR LF; and it names itself.
        Assert.Equal(body.Replace("\n", "\r\n"), Encoding.UTF8.GetString(sent));
        Assert.StartsWith("OrientPyx/", request.Headers.UserAgent.ToString());

        await uploader.PostAsync(new MopUploadRequest("https://mop.example/meos", "7", null, body, Compress: true));
        Assert.Equal("<none>", Header(handler.Seen[^1].Request, "pwd"));
    }

    [Fact]
    public async Task Uploader_ZipsALargeBody_OnlyWhenAllowed()
    {
        var handler = Answering(HttpStatusCode.OK, Ok);
        using var uploader = new MopUploader(new HttpClient(handler));
        var body = MopXml.Document(false, Enumerable.Range(1, 60).Select(i => $"<org id=\"{i}\">Клуб номер {i}</org>\n"));
        Assert.True(Encoding.UTF8.GetByteCount(body) > MopUploadRequest.CompressAbove);

        var zipped = await uploader.PostAsync(new MopUploadRequest("http://mop.example/meos", "1", null, body, Compress: true));
        Assert.True(zipped.Compressed);
        Assert.Equal("application/zip", handler.Seen[^1].Request.Content!.Headers.ContentType!.MediaType);
        using (var archive = new ZipArchive(new MemoryStream(handler.Seen[^1].Body)))
        {
            var entry = Assert.Single(archive.Entries);
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            Assert.Equal(body.Replace("\n", "\r\n"), await reader.ReadToEndAsync());
        }

        var plain = await uploader.PostAsync(new MopUploadRequest("http://mop.example/meos", "1", null, body, Compress: false));
        Assert.False(plain.Compressed);
        Assert.Equal("text/plain", handler.Seen[^1].Request.Content!.Headers.ContentType!.MediaType);
    }

    [Theory]
    [InlineData("<MOPStatus status=\"BADPWD\"/>", MopServerStatus.BadPassword)]
    [InlineData("<?xml version=\"1.0\"?><MOPStatus status=\"BADCMP\"></MOPStatus>", MopServerStatus.BadCompetition)]
    [InlineData("<MOPStatus status=\"NOZIP\"/>", MopServerStatus.NoZip)]
    [InlineData("<MOPStatus status=\"ERROR\"/>", MopServerStatus.Error)]
    [InlineData("<MOPStatus status=\"LATER\"/>", MopServerStatus.Unknown)]
    [InlineData("<html><body>Not here</body></html>", MopServerStatus.NotMop)]
    [InlineData("Server error", MopServerStatus.NotMop)]
    public async Task Uploader_ReadsTheServersAnswer(string answer, MopServerStatus expected)
    {
        using var uploader = new MopUploader(new HttpClient(Answering(HttpStatusCode.OK, answer)));
        Assert.Equal(expected, (await uploader.PostAsync(new MopUploadRequest("https://mop.example/meos", "1", null, "x", false))).Status);
    }

    [Fact]
    public async Task Uploader_Failures_AreClassified()
    {
        // An HTTP error with a MOP answer is still the server's word; without one it is a server failure.
        using (var withStatus = new MopUploader(new HttpClient(Answering(HttpStatusCode.InternalServerError, "<MOPStatus status=\"ERROR\"/>"))))
            Assert.Equal(MopServerStatus.Error, (await withStatus.PostAsync(new MopUploadRequest("https://m.example", "1", null, "x", false))).Status);
        using (var html = new MopUploader(new HttpClient(Answering(HttpStatusCode.BadGateway, "<html>bad gateway</html>"))))
            Assert.Equal(PublishFailureKind.ServerError, (await Assert.ThrowsAsync<PublishException>(() =>
                html.PostAsync(new MopUploadRequest("https://m.example", "1", null, "x", false)))).Kind);

        var noDns = new Handler(_ => throw new HttpRequestException("send failed", new SocketException((int)SocketError.HostNotFound)));
        using (var offline = new MopUploader(new HttpClient(noDns)))
            Assert.Equal(PublishFailureKind.NoDns, (await Assert.ThrowsAsync<PublishException>(() =>
                offline.PostAsync(new MopUploadRequest("https://m.example", "1", null, "x", false)))).Kind);

        using var any = new MopUploader(new HttpClient(Answering(HttpStatusCode.OK, Ok)));
        Assert.Equal(PublishFailureKind.BadRequest, (await Assert.ThrowsAsync<PublishException>(() =>
            any.PostAsync(new MopUploadRequest("mop.example/meos", "1", null, "x", false)))).Kind);
    }

    [Theory]
    [InlineData("12345", "12345")]
    [InlineData(" ab 12-x", "ab12")]
    [InlineData("", "0")]
    [InlineData("Кубок1", "0")]
    public void CompetitionHeader_IsMeosSanitizedId(string id, string header) =>
        Assert.Equal(header, MopUploadRequest.CompetitionHeader(id));
}
