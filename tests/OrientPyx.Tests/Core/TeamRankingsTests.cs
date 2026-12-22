using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Заліки» of a rogaine (Правила, розд. XII, пп. 4, 13.2): one team placed in several rankings of the day — its own
/// group's, another age class's, an additional «Абсолют».
/// </summary>
[Collection(AppCollection.Name)]
public sealed class TeamRankingsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static TimeSpan T(int h, int m) => new(h, m, 0);

    // Three veteran classes with a team each; the oldest is the fastest: V65 60 min, V55 70, V45 80, all controls taken.
    private static async Task<CompetitionBuilder> BuildAsync(string id, params (string Group, string Team, int Minutes)[] teams)
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next(id), discipline: DisciplineId.Rogaine);
        foreach (var cp in await c.AddControlsAsync(1, "31", "42"))
        {
            cp.Points = 50;
            await Store.UpdateControlPointAsync(c.Folder, cp);
        }
        foreach (var group in teams.Select(t => t.Group).Distinct())
            await c.AddGroupAsync(group, "31 42", s => s.TimeLimitSeconds = 3 * 3600);
        var n = 1;
        foreach (var (group, team, minutes) in teams)
            for (var k = 1; k <= 2; k++, n++)
            {
                await c.AddRunnerAsync(team + k, $"{n}", $"{1000 + n}", group, T(10, 0), team: team);
                await c.AddReadoutAsync(1, $"{1000 + n}", "31 42", T(10, 0), T(10, 0) + TimeSpan.FromMinutes(minutes));
            }
        await c.SelectAsync();
        return c;
    }

    private static readonly (string, string, int)[] Veterans = [("Ч45", "V45", 80), ("Ч55", "V55", 70), ("Ч65", "V65", 60)];

    private static TeamRankingLink In(CompetitionBuilder c, string ranking, string group) =>
        new(TeamRankingKey.OfGroup(c.Groups[ranking].Id), c.Groups[group].Id);

    private static async Task<TeamRankingKey> AddAbsoluteAsync(CompetitionBuilder c, params string[] groups)
    {
        var id = Guid.NewGuid();
        Assert.Equal(TeamRankingNameResult.Saved, await Editor.SaveTeamRankingNameAsync(id, "Абсолют"));
        var key = TeamRankingKey.Additional(id);
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges
        {
            Add = groups.Select(g => new TeamRankingLink(key, c.Groups[g].Id)).ToList()
        });
        return key;
    }

    private static string Places(ParticipantDayResult r) =>
        string.Join(", ", r.ExtraPlaces.Select(p => $"{p.Name}:{p.Place}"));

    [Fact]
    public async Task ATeamHasAPlaceInEveryRanking_AndTheAddedTeamsMoveTheGroupsPlaces()
    {
        var c = await BuildAsync("ranks", Veterans);
        var before = await c.ResultsAsync();
        Assert.All(before.Values, r => Assert.Equal((1, 0), (r.Place, r.ExtraPlaces.Count)));

        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges
        {
            Add = [In(c, "Ч45", "Ч55"), In(c, "Ч45", "Ч65"), In(c, "Ч55", "Ч65")]
        });
        await AddAbsoluteAsync(c, "Ч45", "Ч65");

        var r = await c.ResultsAsync();
        Assert.Equal((1, "Ч45:1, Ч55:1, Абсолют:1"), (r["V651"].Place, Places(r["V651"])));
        Assert.Equal((2, "Ч45:2"), (r["V551"].Place, Places(r["V551"])));
        Assert.Equal((3, "Абсолют:2"), (r["V451"].Place, Places(r["V451"])));
        // The result itself is the same everywhere.
        Assert.Equal((100, before["V451"].ResultTime), (r["V451"].Score, r["V451"].ResultTime));
    }

    [Fact]
    public async Task TeamsOfDifferentGroupsShareAPlace()
    {
        var c = await BuildAsync("ranktie", ("Ч45", "A", 60), ("Ч55", "B", 60), ("Ч55", "C", 90));
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "Ч45", "Ч55")] });

        var r = await c.ResultsAsync();
        Assert.Equal((1, 1, 2), (r["A1"].Place, r["B1"].Place, r["C1"].Place));
        Assert.Equal(("Ч45:1", "Ч45:3"), (Places(r["B1"]), Places(r["C1"])));
    }

    [Fact]
    public async Task AGroupUnderOtherConditions_DoesNotCount()
    {
        var c = await BuildAsync("rankdiff", Veterans);
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "Ч45", "Ч55"), In(c, "Ч45", "Ч65")] });
        await c.UpdateGroupSettingsAsync("Ч65", 1, s => { s.TimeLimitSeconds = 2 * 3600; s.PunchIntervalSeconds = 30; });

        var r = await c.ResultsAsync();
        Assert.Empty(r["V651"].ExtraPlaces);
        Assert.Equal(2, r["V451"].Place);
        var ranking = (await Editor.GetTeamRankingsAsync()).Rankings.Single(x => x.Name == "Ч45");
        Assert.Equal(TeamRankingMismatch.TimeLimit | TeamRankingMismatch.PunchInterval, ranking.Rejected[c.Groups["Ч65"].Id]);

        var issues = await Editor.GetDayReadinessAsync(c.Day(1).Id);
        var issue = Assert.Single(issues.Issues, i => i.Kind == ReadinessKind.TeamRankingConditions);
        Assert.Equal(ReadinessSeverity.Error, issue.Severity);
    }

    [Fact]
    public async Task ThePointsAreByTheChosenRanking_WithTheRuleOfTheTeamsGroup()
    {
        var c = await BuildAsync("rankpts", Veterans);
        var app = Sp.GetRequiredService<IAppStore>();
        var rule = await app.AddPointsRuleAsync(PointsRuleKind.Table);
        rule.TableJson = PointsTable.Serialize([100m, 90m, 80m]);
        await app.UpdatePointsRuleAsync(rule);
        foreach (var g in new[] { "Ч45", "Ч55", "Ч65" })
            await c.UpdateGroupSettingsAsync(g, 1, s => s.PointsRuleId = rule.Id);
        var absolute = await AddAbsoluteAsync(c, "Ч45", "Ч55", "Ч65");
        Assert.Equal([100m, 100m, 100m], await PointsAsync());

        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Points = [new(absolute, c.Groups["Ч45"].Id)] });
        Assert.Equal([80m, 100m, 100m], await PointsAsync());

        // Out of the ranking — back to the own one.
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Remove = [new(absolute, c.Groups["Ч45"].Id)] });
        Assert.Equal([100m, 100m, 100m], await PointsAsync());

        async Task<decimal?[]> PointsAsync()
        {
            var r = await c.ResultsAsync();
            return [r["V451"].Points, r["V551"].Points, r["V651"].Points];
        }
    }

    // A team of «Ч» that wins «ЧО» gets the master's title of «ЧО», by its «Рівень розрядів» and «МС (к-сть)».
    [Fact]
    public async Task ARunnerGetsTheHighestRankOfTheRankings()
    {
        var c = await BuildAsync("rankmsu",
            ("Ч", "A", 60), ("Ч", "B", 61), ("ЧО", "C", 62), ("ЧО", "D", 63));
        await c.UpdateGroupSettingsAsync("Ч", 1, s => s.RankLevel = GroupRankLevel.Adult);
        await c.UpdateGroupSettingsAsync("ЧО", 1, s => { s.RankLevel = GroupRankLevel.Adult; s.MasterCount = 1; });
        var i = 0;
        foreach (var p in c.Runners.Values.ToList())
        {
            var region = new Region { Name = $"Область {i++}" };
            await Store.AddRegionAsync(c.Folder, region);
            p.Rank = "МСУ";
            p.RegionId = region.Id;
            await Store.UpdateParticipantAsync(c.Folder, p);
        }
        Assert.NotEqual("МСУ", (await c.ResultsAsync())["A1"].AwardedRank);

        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "ЧО", "Ч")] });
        var r = await c.ResultsAsync();
        Assert.Equal("МСУ", r["A1"].AwardedRank);
        Assert.NotEqual("МСУ", r["B1"].AwardedRank);
        Assert.NotEqual("МСУ", r["C1"].AwardedRank);
    }

    [Fact]
    public async Task TheProtocolPrintsATablePerRanking_WithTheTeamsOwnGroup()
    {
        var c = await BuildAsync("rankprot", Veterans);
        var plain = await c.ProtocolDataAsync();
        Assert.Same(plain.Groups, plain.Sections);

        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "Ч45", "Ч65")] });
        await AddAbsoluteAsync(c, "Ч45", "Ч55", "Ч65");
        var data = await c.ProtocolDataAsync();
        // Everything that counts runners still sees each once.
        Assert.Equal(6, data.Groups.Sum(g => g.Rows.Count));
        Assert.Equal(["Ч45", "Ч55", "Ч65", "Абсолют"], data.Sections.OrderBy(s => s.Order).Select(s => s.Name));
        Assert.Equal([4, 2, 2, 6], data.Sections.OrderBy(s => s.Order).Select(s => s.Rows.Count));

        var settings = new ResultProtocolSettings
        {
            Columns =
            [
                new() { Column = ProtocolColumn.Place }, new() { Column = ProtocolColumn.FullName },
                new() { Column = ProtocolColumn.Extra, Key = ExtraResultColumn.RankingGroup.Key },
                new() { Column = ProtocolColumn.Extra, Key = ExtraResultColumn.RankingPlaces.Key }
            ]
        };
        foreach (var column in settings.Columns)
            column.Visible = true;
        var labels = new ProtocolLabels("T", new Dictionary<ProtocolColumn, string>(), "", "", "", "");
        var document = Sp.GetRequiredService<IResultProtocolBuilder>().Build(data, settings, labels);
        string[] Teams(string section) => document.Sections.Single(s => s.GroupName == section).Rows
            .Where(r => r.IsTeamHeader).Select(r => string.Join("|", r.Cells)).ToArray();
        Assert.Equal(["1|V65|Ч65|Ч45 – 1, Абсолют – 1", "2|V45|Ч45|Абсолют – 3"], Teams("Ч45"));
        Assert.Equal(["1|V65|Ч65|Ч45 – 1, Абсолют – 1", "2|V55|Ч55|Абсолют – 2", "3|V45|Ч45|Абсолют – 3"], Teams("Абсолют"));
        // «Група» stays out of a table of one group.
        Assert.Equal([2], document.Sections.Single(s => s.GroupName == "Ч55").HiddenColumns);
    }

    [Fact]
    public async Task EveryOutputShowsTheRankings_AndTheSiteKeepsARowPerRunner()
    {
        var c = await BuildAsync("rankout", Veterans);
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "Ч45", "Ч65")] });
        await AddAbsoluteAsync(c, "Ч45", "Ч55", "Ч65");
        var day = c.Day(1).Id;

        // The winners' list: a team is a winner of every ranking.
        var winners = Sp.GetRequiredService<IWinnersPrintBuilder>().BuildForDay(
            await c.ProtocolDataAsync(), Labels.Make<WinnersPrintHeader>(), Labels.Make<WinnersPrintLabels>(), 1);
        Assert.Equal(["Ч45", "Ч55", "Ч65", "Абсолют"], winners.Groups.Select(g => g.GroupName));

        // The monitor: the additional ranking is a table that a file can pick.
        var file = MonitorFile.New("a.html", "A") with { GroupNames = ["Абсолют"] };
        var monitor = await Editor.BuildMonitorPreviewAsync(day, file, ResultColumnSelection.Default, Labels.Make<MonitorLabels>());
        var html = System.Text.Encoding.UTF8.GetString(Sp.GetRequiredService<IMonitorHtmlWriter>().Write(monitor!));
        Assert.Contains("V65", html);
        Assert.Contains("V55", html);
        Assert.Contains("Абсолют", html);

        // Online: a runner once, in their own group, with the other places in a column.
        var online = await Editor.GetOnlineResultsSnapshotAsync(day);
        Assert.Equal(6, online.Rows.Count);
        Assert.Equal(["Ч45", "Ч55", "Ч65"], online.Groups.Select(g => g.Name));
        Assert.Equal("Ч45 – 1, Абсолют – 1", online.Rows.First(r => r.FullName == "V651").Extra[ExtraResultColumn.RankingPlaces.Key]);
        var column = Assert.Single(online.ExtraColumns, e => e.Key == ExtraResultColumn.RankingPlaces.Key);
        Assert.True(column.ShownByDefault);
        Assert.DoesNotContain(online.ExtraColumns, e => e.Key == ExtraResultColumn.RankingGroup.Key);

        // IOF XML: a class per ranking, the team in each of its classes.
        var iof = Sp.GetRequiredService<IIofExportBuilder>().BuildResultList(
            await Editor.GetIofExportDataAsync([day], IofListKind.ResultList), Checks.IofOptions with { Groups = null });
        var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(Sp.GetRequiredService<IIofXmlWriter>().Write(iof)).TrimStart('\uFEFF'));
        System.Xml.Linq.XNamespace ns = xml.Root!.Name.Namespace;
        var classes = xml.Root.Elements(ns + "ClassResult")
            .ToDictionary(e => e.Element(ns + "Class")!.Element(ns + "Name")!.Value, e => e.Elements(ns + "TeamResult").Count());
        Assert.Equal(new Dictionary<string, int> { ["Ч45"] = 2, ["Ч55"] = 1, ["Ч65"] = 1, ["Абсолют"] = 3 }, classes);
    }

    [Fact]
    public async Task TheSuggestionFollowsTheAgeClasses()
    {
        string[] names = ["Ч", "ЧО", "Ч20", "Ч23", "Ч45", "Ч55", "Ч65", "Ж", "Ж45", "МІКС", "МІКС45", "Відкрита"];
        var groups = names.Select(n => new TeamRankingGroupRow(Guid.NewGuid(), n, 0)).ToList();
        var name = groups.ToDictionary(g => g.GroupId, g => g.Name);
        var links = TeamRankingSuggestion.For(groups);
        string Of(string target) => string.Join(" ", links.Where(l => name[l.Ranking.Id] == target).Select(l => name[l.GroupId]));

        Assert.Equal("Ч20 Ч23 Ч45 Ч55 Ч65", Of("Ч"));
        Assert.Equal("Ч Ч20 Ч23 Ч45 Ч55 Ч65", Of("ЧО"));
        Assert.Equal("Ч20", Of("Ч23"));
        Assert.Equal("Ч55 Ч65", Of("Ч45"));
        Assert.Equal("Ч65", Of("Ч55"));
        Assert.Equal("", Of("Ч65"));
        Assert.Equal("Ж45", Of("Ж"));
        Assert.Equal("МІКС45", Of("МІКС"));
        Assert.Equal("", Of("Відкрита"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ANameIsTakenOnceADay_AndTheAdditionalRankingsMove()
    {
        var c = await BuildAsync("rankname", Veterans);
        var absolute = (await AddAbsoluteAsync(c)).Id;
        var second = Guid.NewGuid();
        Assert.Equal(TeamRankingNameResult.Taken, await Editor.SaveTeamRankingNameAsync(second, " абсолют "));
        Assert.Equal(TeamRankingNameResult.Taken, await Editor.SaveTeamRankingNameAsync(second, "Ч45"));
        Assert.Equal(TeamRankingNameResult.Blank, await Editor.SaveTeamRankingNameAsync(second, " "));
        Assert.Equal(TeamRankingNameResult.Saved, await Editor.SaveTeamRankingNameAsync(second, "Ветерани"));
        Assert.Equal(TeamRankingNameResult.Saved, await Editor.SaveTeamRankingNameAsync(absolute, "Абсолют"));

        await Editor.MoveTeamRankingAsync(second, -1);
        Assert.Equal(["Ч45", "Ч55", "Ч65", "Ветерани", "Абсолют"], (await Editor.GetTeamRankingsAsync()).Rankings.Select(r => r.Name));
    }

    [Fact]
    public async Task RankingsAreCopiedFromAnotherDay()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("rankcopy"), dayCount: 2, discipline: DisciplineId.Rogaine);
        await c.AddControlsAsync(1, "31");
        await c.AddControlsAsync(2, "31");
        foreach (var g in new[] { "Ч45", "Ч55" })
            await c.AddGroupAsync(g, "31");
        await c.SelectAsync(1);
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "Ч45", "Ч55")] });
        var absolute = await AddAbsoluteAsync(c, "Ч45", "Ч55");
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Points = [new(absolute, c.Groups["Ч55"].Id)] });

        await c.SelectAsync(2);
        await Editor.SaveTeamRankingNameAsync(Guid.NewGuid(), "Старий");
        await Editor.ChangeTeamRankingsAsync(await Editor.CopyTeamRankingsFromDayAsync(c.Day(1).Id));

        var data = await Editor.GetTeamRankingsAsync();
        Assert.Equal(["Ч45", "Ч55", "Абсолют"], data.Rankings.Select(r => r.Name));
        Assert.Equal([2, 1, 2], data.Rankings.Select(r => r.GroupIds.Count));
        Assert.Equal(data.Rankings[2].Key, data.PointsRanking[c.Groups["Ч55"].Id]);
        Assert.NotEqual(absolute, data.Rankings[2].Key);
    }

    [Fact]
    public async Task AMergedGroupPassesItsRankings_ADeletedOneLeavesThem()
    {
        var c = await BuildAsync("rankmerge", Veterans);
        await Editor.ChangeTeamRankingsAsync(new TeamRankingChanges { Add = [In(c, "Ч45", "Ч55"), In(c, "Ч55", "Ч65")] });
        await AddAbsoluteAsync(c, "Ч55", "Ч65");

        await Store.MergeGroupAsync(c.Folder, c.Groups["Ч55"].Id, c.Groups["Ч45"].Id);
        var data = await Editor.GetTeamRankingsAsync();
        Assert.Equal([["Ч45", "Ч65"], ["Ч65"], ["Ч45", "Ч65"]], data.Rankings.Select(Groups));

        var settings = await c.GetGroupSettingsAsync("Ч65", 1);
        await Store.DeleteGroupDaySettingsAsync(c.Folder, settings.Id);
        Assert.Equal([["Ч45"], ["Ч45"]], (await Editor.GetTeamRankingsAsync()).Rankings.Select(Groups));

        string[] Groups(TeamRankingInfo r) => r.GroupIds.Select(id => c.Groups.Single(g => g.Value.Id == id).Key).ToArray();
    }
}
