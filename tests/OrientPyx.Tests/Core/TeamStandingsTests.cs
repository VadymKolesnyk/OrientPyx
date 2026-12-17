using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Core.Mcp;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The overall team standings over a real competition: the data is the protocols' (places and «Очки» the groups' rules
/// gave), a relay counts for the region when both runners are of it, the settings round-trip through the event DB.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class TeamStandingsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static TimeSpan T(int h, int m) => new(h, m, 0);

    [Fact]
    public async Task Standing_AddsUpTheProtocolsPoints_ARelayOfOneRegionCounts()
    {
        var app = Sp.GetRequiredService<IAppStore>();
        var table = await app.AddPointsRuleAsync(PointsRuleKind.Table);
        table.Name = "team standing points"; table.TableJson = "[10,8,6]";
        await app.UpdatePointsRuleAsync(table);

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("tstand"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31", s => s.PointsRuleId = table.Id);
        await c.AddGroupAsync("R", "31", s =>
        {
            s.PointsRuleId = table.Id; s.DisciplineOverride = DisciplineId.Relay; s.LegCount = 2; s.MassStartTime = T(10, 0);
        });
        await c.AddGroupAsync("OPEN", "31", s => s.PointsRuleId = Guid.Empty);
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var kyiv = (await editor.AddRegionAsync("Київ"))!.Id;
        var odesa = (await editor.AddRegionAsync("Одеса"))!.Id;

        async Task Runner(string name, string chip, string group, Guid region, TimeSpan? start, TimeSpan finish)
        {
            await c.AddRunnerAsync(name, "", chip, group, start, configure: p => p.RegionId = region);
            await c.AddReadoutAsync(1, chip, "31", null, finish);
        }
        await Runner("K1", "7001", "Ч21", kyiv, T(10, 0), T(10, 20));
        await Runner("O1", "7002", "Ч21", odesa, T(10, 0), T(10, 25));
        await Runner("K2", "7003", "Ч21", kyiv, T(10, 0), T(10, 30));
        await Runner("X", "7004", "OPEN", odesa, T(10, 0), T(10, 10));
        await Runner("K3", "7011", "R", kyiv, null, T(10, 20));
        await Runner("K4", "7012", "R", kyiv, null, T(10, 40));
        await Runner("O2", "7021", "R", odesa, null, T(10, 22));
        await Runner("K5", "7022", "R", kyiv, null, T(10, 45));
        await c.AddRelayTeamAsync("R", 1, "Київ", 1, ("K3", 1), ("K4", 2));
        await c.AddRelayTeamAsync("R", 2, "Збірна", 1, ("O2", 1), ("K5", 2));
        await c.SelectAsync();

        var data = await editor.GetTeamStandingsDataAsync([c.Day(1).Id]);
        var sections = Assert.Single(data.Days).Sections.ToDictionary(s => s.GroupName);
        Assert.Equal(CompetitorModel.Individual, sections["Ч21"].Competitors);
        Assert.Equal(CompetitorModel.TeamWithLegs, sections["R"].Competitors);
        Assert.True(sections["R"].HasPointsRule);
        Assert.False(sections["OPEN"].HasPointsRule);
        Assert.Equal([10m, 8m], sections["R"].Teams.OrderBy(t => t.Place).Select(t => t.Points!.Value));

        var standing = new TeamStanding
        {
            Name = "КЧУ",
            GroupIds = [c.Groups["Ч21"].Id, c.Groups["R"].Id],
            Days = [new TeamStandingDay { DayId = c.Day(1).Id, DayNumber = 1 }],
            IndividualCount = 2,
            TeamResultCount = 1,
            UseTeamNumber = false,
        };
        var result = Sp.GetRequiredService<ITeamStandingsBuilder>().Build(standing, data);
        Assert.Equal([("Київ", 26m, 1), ("Одеса", 8m, 2)], result.Teams.Select(t => (t.Name, t.Total, t.Place!.Value)));
        Assert.Equal("Збірна", Assert.Single(result.MixedTeams).Name);
        Assert.Empty(result.Warnings);                     // OPEN has no rule, but it is not a group of the standing

        // The settings: one JSON row per competition, the days kept in step.
        Assert.Empty((await editor.GetTeamStandingsSettingsAsync()).Standings);
        await editor.SaveTeamStandingsSettingsAsync(new TeamStandingsSettings { Standings = [standing], SelectedId = standing.Id });
        var read = await editor.GetTeamStandingsSettingsAsync();
        var back = Assert.Single(read.Standings);
        Assert.Equal((standing.Id, "КЧУ", 2, 1), (back.Id, back.Name, back.IndividualCount, back.TeamResultCount));
        Assert.Equal(standing.Id, read.SelectedId);
        Assert.Equal([c.Day(1).Id], back.Days.Select(d => d.DayId));

        // «Перевірка готовності дня»: the «Збірна» relay counts for nobody; a team above the standing's maximum.
        var readiness = await editor.GetDayReadinessAsync(c.Day(1).Id);
        var mixed = Assert.Single(readiness.Issues, i => i.Kind == ReadinessKind.MixedScoringTeam);
        Assert.Equal(ReadinessTarget.RelayTeam, mixed.Target);
        Assert.Equal(["Збірна", "КЧУ", "Київ, Одеса"], mixed.Args);
        Assert.DoesNotContain(readiness.Issues, i => i.Kind == ReadinessKind.ScoringTeamTooLarge);

        standing.MaxMembers = 3;
        await editor.SaveTeamStandingsSettingsAsync(new TeamStandingsSettings { Standings = [standing] });
        var large = Assert.Single((await editor.GetDayReadinessAsync(c.Day(1).Id)).Issues, i => i.Kind == ReadinessKind.ScoringTeamTooLarge);
        Assert.Equal(["Київ", "КЧУ", "5", "3"], large.Args);
        Assert.Equal(ReadinessTarget.TeamStandings, large.Target);

        // A day the standing does not count is not checked.
        standing.Days[0].Counted = false;
        await editor.SaveTeamStandingsSettingsAsync(new TeamStandingsSettings { Standings = [standing] });
        Assert.DoesNotContain((await editor.GetDayReadinessAsync(c.Day(1).Id)).Issues,
            i => i.Kind is ReadinessKind.MixedScoringTeam or ReadinessKind.ScoringTeamTooLarge);
        standing.Days[0].Counted = true;
        await editor.SaveTeamStandingsSettingsAsync(new TeamStandingsSettings { Standings = [standing] });

        // The assistant reads the same standing.
        var answer = await McpKit.CallAsync("team_standings", new { standing = "кчу", details = true });
        var only = Assert.Single(answer.GetProperty("standings").EnumerateArray());
        var teams = only.GetProperty("teams").EnumerateArray().ToList();
        Assert.Equal(["Одеса", "Київ"], teams.Select(t => t.GetProperty("team").GetString()));   // Київ out of competition: last
        Assert.Equal(26m, teams[1].GetProperty("total").GetDecimal());
        Assert.Equal("Збірна", Assert.Single(only.GetProperty("mixed_teams").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(5, teams[1].GetProperty("members").GetArrayLength());
        Assert.Contains("no standing", (await McpKit.ErrorAsync("team_standings", new { standing = "ветерани" })), StringComparison.OrdinalIgnoreCase);

        // Online: only a standing with «Публікувати онлайн», over its counted days.
        Assert.Empty((await editor.GetOnlineTeamStandingsAsync()).Standings);
        standing.PublishOnline = true;
        await editor.SaveTeamStandingsSettingsAsync(new TeamStandingsSettings { Standings = [standing] });
        var online = Assert.Single((await editor.GetOnlineTeamStandingsAsync()).Standings);
        Assert.Equal((standing.Id, "КЧУ"), (online.Id, online.Name));
        Assert.Equal([1], online.DayNumbers);
        // Київ has 5 people, more than 3: out of competition — no place, at the end; Одеса is first.
        Assert.Equal([("Одеса", (int?)1, 8m, false), ("Київ", null, 26m, true)],
            online.Teams.Select(t => (t.Team, t.Place, t.Total, t.OutOfCompetition)));
        Assert.Equal(kyiv.ToString("N"), online.Teams[1].Key);
        Assert.Equal([26m], online.Teams[1].Days);

        // «поза конкурсом» ticked off on the page keeps it in.
        standing.OversizedInCompetition = [online.Teams[1].Key];
        await editor.SaveTeamStandingsSettingsAsync(new TeamStandingsSettings { Standings = [standing] });
        online = Assert.Single((await editor.GetOnlineTeamStandingsAsync()).Standings);
        Assert.Equal([("Київ", 1, 26m), ("Одеса", 2, 8m)], online.Teams.Select(t => (t.Team, t.Place!.Value, t.Total)));
    }
}
