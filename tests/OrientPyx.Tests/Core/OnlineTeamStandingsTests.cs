using System.Net;
using System.Text.Json;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Online;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The team standings online (docs/online-snapshot.md, «team_standings»): the rows go to their own table only when they
/// changed, the rows of a withdrawn standing or a vanished team are deleted, display_config tells the site which
/// standings there are, and a project without the table keeps publishing everything else.
/// </summary>
public sealed class OnlineTeamStandingsTests
{
    private static readonly OnlineApiSettings Api = new("https://example.invalid", "key", "", 15);
    private static readonly Guid Kchu = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static OnlinePublishSettings Publish() => OnlinePublishSettings.Default("cup", "Cup", "");

    private static OnlineTeamStandings Standings(params (string Key, string Team, int? Place, decimal Total)[] teams) =>
        new([new OnlineTeamStanding(Kchu, "КЧУ", [1, 2], teams.Select(t => new OnlineTeamStandingRow(t.Key, t.Team, t.Place, t.Total, [t.Total, 0m])).ToList())]);

    private static OnlineResultsSnapshot Snapshot(OnlineTeamStandings? standings) =>
        new OnlineResultsSnapshot([new OnlineDay(1, ""), new OnlineDay(2, "")], 1, [new OnlineGroup("Ч21", null, null, 0)],
            [
                new OnlineResultRow(5, "Ч21", "Бігун", "", "", "", "", "", null, null, null, null,
                    null, null, FinishStatus.None, HasReadout: false, OutOfCompetition: false),
            ]) { TeamStandings = standings };

    [Fact]
    public async Task Publisher_SendsChangedStandings_DeletesTheGoneRows_ListsThemInDisplayConfig()
    {
        var site = new Site();
        using var publisher = new SupabaseResultPublisher(new HttpClient(site));

        await publisher.PublishAsync(Publish(), Api, Snapshot(Standings(("a1", "Київ 1", 1, 26m), ("b2", "Одеса 2", 2, 8m))));
        var rows = Assert.Single(site.Posts("team_standings"));
        Assert.Equal(["Київ 1", "Одеса 2"], rows.Select(r => r.GetProperty("team").GetString()));
        var first = rows[0];
        Assert.Equal(("cup", Kchu.ToString("D"), "КЧУ", "a1", 1, 26m), (first.GetProperty("event").GetString(),
            first.GetProperty("standing_id").GetString(), first.GetProperty("standing").GetString(),
            first.GetProperty("team_key").GetString(), first.GetProperty("rk").GetInt32(), first.GetProperty("total").GetDecimal()));
        Assert.Equal([26m, 0m], first.GetProperty("days").EnumerateArray().Select(d => d.GetDecimal()));
        Assert.Equal([$"event=eq.cup&standing_id=not.in.({Kchu:D})", $"event=eq.cup&standing_id=eq.{Kchu:D}&team_key=not.in.(a1,b2)"],
            site.Deletes("team_standings"));
        var listed = Assert.Single(site.DisplayConfigs().Last().GetProperty("teamStandings").EnumerateArray());
        Assert.Equal("КЧУ", listed.GetProperty("name").GetString());
        Assert.Equal([1, 2], listed.GetProperty("days").EnumerateArray().Select(d => d.GetInt32()));

        // Unchanged (or not given with the snapshot): nothing sent; the events row is not sent again either.
        await publisher.PublishAsync(Publish(), Api, Snapshot(Standings(("a1", "Київ 1", 1, 26m), ("b2", "Одеса 2", 2, 8m))));
        await publisher.PublishAsync(Publish(), Api, Snapshot(null));
        Assert.Single(site.Posts("team_standings"));
        Assert.Single(site.DisplayConfigs());

        // Withdrawn: every row of the competition goes, and display_config no longer lists it.
        await publisher.PublishAsync(Publish(), Api, Snapshot(OnlineTeamStandings.Empty));
        Assert.Equal("event=eq.cup", site.Deletes("team_standings").Last());
        Assert.False(site.DisplayConfigs().Last().TryGetProperty("teamStandings", out _));

        // «Перезавантажити за всі дні» clears the table too.
        await publisher.ClearEventAsync(Api, "cup");
        Assert.Equal("event=eq.cup", site.Deletes("team_standings").Last());
        Assert.False(publisher.StandingsUnsupported);
    }

    [Fact]
    public async Task Publisher_WithoutTheTable_KeepsPublishingTheRest()
    {
        var site = new Site { RejectStandings = true };
        using var publisher = new SupabaseResultPublisher(new HttpClient(site));

        // Nothing to publish: a missing table is not a problem worth a warning.
        await publisher.PublishAsync(Publish(), Api, Snapshot(OnlineTeamStandings.Empty));
        Assert.False(publisher.StandingsUnsupported);

        await publisher.PublishAsync(Publish(), Api, Snapshot(Standings(("a1", "Київ 1", 1, 26m))));
        Assert.True(publisher.StandingsUnsupported);
        Assert.Equal(2, site.Posts("results").Count);
        Assert.True(site.DisplayConfigs().Last().TryGetProperty("teamStandings", out _));

        // The next tick takes the standings off display_config, so the site shows no empty tab.
        await publisher.PublishAsync(Publish(), Api, Snapshot(Standings(("a1", "Київ 1", 1, 26m))));
        Assert.False(site.DisplayConfigs().Last().TryGetProperty("teamStandings", out _));
        Assert.Equal(3, site.Posts("results").Count);

        publisher.ResetMetadata();
        Assert.False(publisher.StandingsUnsupported);
    }

    // A PostgREST stand-in: records every upsert body and delete filter per table; optionally has no team_standings table.
    private sealed class Site : HttpMessageHandler
    {
        private readonly List<(string Table, HttpMethod Method, string Query, string Body)> _requests = [];

        public bool RejectStandings { get; init; }

        public List<JsonElement[]> Posts(string table) => _requests
            .Where(r => r.Table == table && r.Method == HttpMethod.Post)
            .Select(r => JsonDocument.Parse(r.Body).RootElement.EnumerateArray().ToArray())
            .ToList();

        public List<string> Deletes(string table) => _requests
            .Where(r => r.Table == table && r.Method == HttpMethod.Delete)
            .Select(r => r.Query)
            .ToList();

        public List<JsonElement> DisplayConfigs() => Posts("events").Select(rows => rows[0].GetProperty("display_config")).ToList();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var table = uri.AbsolutePath.Split('/').Last();
            var query = Uri.UnescapeDataString(uri.Query.TrimStart('?'));
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            _requests.Add((table, request.Method, query, body));
            if (RejectStandings && table == "team_standings")
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"message":"relation \"public.team_standings\" does not exist"}"""),
                };
            if (table == "results" && request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }
}
