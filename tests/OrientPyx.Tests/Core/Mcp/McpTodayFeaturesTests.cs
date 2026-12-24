using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mcp;
using OrientPyx.BusinessLogic.Services.AutoBackup;
using OrientPyx.BusinessLogic.Services.Mcp;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core.Mcp;

/// <summary>The assistant and the features of the 2026-12-20 set: seeding / pursuit draw, clock offsets, backups, removed legs, group order, IOF lists.</summary>
[Collection(AppCollection.Name)]
public sealed class McpTodayFeaturesTests
{
    private static async Task<(CompetitionBuilder C, string Id)> TwoDaysAsync(string prefix)
    {
        var c = await McpKit.CompetitionAsync(prefix, days: 2);
        await c.SelectAsync(2);
        McpKit.Ui.Reset();
        return (c, c.Summary.Identifier);
    }

    private static List<(string Name, string Start, string Group, JsonElement Row)> StartList(JsonElement preview) =>
        preview.GetProperty("preview").GetProperty("start_list").EnumerateArray()
            .Select(r => (r.GetProperty("name").GetString()!, r.GetProperty("start").GetString()!, r.GetProperty("group").GetString()!, r)).ToList();

    [Fact]
    public async Task DrawLanes_WithoutSeeding_ShowsNoRatingAndNoGap()
    {
        var (c, id) = await TwoDaysAsync("mcpdrawplain");
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var preview = await McpKit.CallAsync("draw_start_times", new
            {
                competition = id, day = 2, settings = new { global_start = "11:00:00", interval = "00:02:00" },
            });
            Assert.All(StartList(preview), r =>
            {
                Assert.False(r.Row.TryGetProperty("rating", out _));
                Assert.False(r.Row.TryGetProperty("gap", out _));
            });
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task DrawLanes_Seeded_BestStartsLastWithTheRatingShown()
    {
        var (c, id) = await TwoDaysAsync("mcpdrawseed");
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var preview = await McpKit.CallAsync("draw_start_times", new
            {
                competition = id, day = 2,
                settings = new { global_start = "11:00:00", interval = "00:02:00" },
                seeding = new { enabled = true, source = "previous_day_place" },
            });
            var men = StartList(preview).Where(r => r.Group == "Ч21").OrderBy(r => r.Start).Select(r => r.Name).ToList();
            // Day 1: Коваль 1st (30 min), Бондар 2nd (40 min), Шевченко MP (unrated, starts first).
            Assert.Equal(["Шевченко Петро", "Бондар Іван", "Коваль Олег"], men);
            var best = StartList(preview).Single(r => r.Name == "Коваль Олег").Row;
            Assert.Equal("1", best.GetProperty("rating").GetString());
            Assert.Equal("previous_day_place", preview.GetProperty("preview").GetProperty("arrangement").GetProperty("seeding").GetProperty("source").GetString());

            await McpKit.CallAsync("apply_plan", new { plan_id = preview.GetProperty("plan_id").GetString() });
            var start = async (string n) => (await c.GetLinkAsync(n, 2)).StartTime!.Value;
            Assert.True(await start("Коваль Олег") > await start("Бондар Іван"));
            Assert.True(await start("Бондар Іван") > await start("Шевченко Петро"));
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task DrawClassic_Pursuit_SavesTheStartAndTheGap()
    {
        var (c, id) = await TwoDaysAsync("mcpdrawpursuit");
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var args = new
            {
                competition = id, day = 2, method = "classic",
                settings = new { rows = new[] { new { group_id = c.Groups["Ч21"].Id, selected = true, start = "11:00:00", interval = "00:01:00" } } },
                group_methods = new Dictionary<string, string> { ["Ч21"] = "pursuit" },
                pursuit = new { days = new[] { 1 }, basis = "time", max_gap = "00:30:00", restart_after = "00:31:00" },
            };
            var preview = await McpKit.CallAsync("draw_start_times", args);
            var list = StartList(preview).ToDictionary(r => r.Name);
            Assert.Equal("11:00:00", list["Коваль Олег"].Start);
            Assert.Equal("11:10:00", list["Бондар Іван"].Start);
            Assert.Equal(600, list["Бондар Іван"].Row.GetProperty("gap_s").GetDouble());
            Assert.True(list["Бондар Іван"].Row.TryGetProperty("total", out _));
            // MP on day 1: no total, starts at the restart.
            Assert.Equal("11:31:00", list["Шевченко Петро"].Start);
            Assert.False(list["Шевченко Петро"].Row.TryGetProperty("gap", out _));

            await McpKit.CallAsync("apply_plan", new { plan_id = preview.GetProperty("plan_id").GetString() });
            Assert.Equal(TimeSpan.FromMinutes(10), (await c.GetLinkAsync("Бондар Іван", 2)).HandicapGap);
            Assert.Null((await c.GetLinkAsync("Шевченко Петро", 2)).HandicapGap);

            // The gap is read back: the participant card, the start list report, the analytics table.
            var card = await McpKit.CallAsync("get_participant", new { participant = "Бондар Іван", include_splits = false });
            Assert.Equal(600, card.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("day").GetInt32() == 2).GetProperty("handicap_gap_s").GetDouble());
            var (_, rows) = await McpKit.QueryAsync("select handicap_gap_s from entries where day = 2 and participant_id = '" + c.Runners["Бондар Іван"].Id + "'");
            Assert.Equal(600, rows.Single()[0].GetDouble());

            // A plain draw clears it again (as the page does).
            var plain = await McpKit.CallAsync("draw_start_times", new
            {
                competition = id, day = 2, method = "classic",
                settings = new { rows = new[] { new { group_id = c.Groups["Ч21"].Id, selected = true, start = "11:00:00", interval = "00:01:00" } } },
                group_methods = new Dictionary<string, string> { ["Ч21"] = "draw" },
            });
            await McpKit.CallAsync("apply_plan", new { plan_id = plain.GetProperty("plan_id").GetString() });
            Assert.Null((await c.GetLinkAsync("Бондар Іван", 2)).HandicapGap);
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task Draw_RefusesWhatDoesNotFit()
    {
        var (c, id) = await TwoDaysAsync("mcpdrawrefuse");
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            Assert.Contains("classic", await McpKit.ErrorAsync("draw_start_times", new { competition = id, day = 2, pursuit = new { days = new[] { 1 } } }));
            var rows = new { rows = new[] { new { group_id = c.Groups["Ч21"].Id, selected = true, start = "11:00:00", interval = "00:01:00" } } };
            Assert.Contains("earlier", await McpKit.ErrorAsync("draw_start_times", new
            {
                competition = id, day = 2, method = "classic", settings = rows,
                group_methods = new Dictionary<string, string> { ["Ч21"] = "pursuit" }, pursuit = new { days = new[] { 2 } },
            }));
            Assert.Contains("seeding.days", await McpKit.ErrorAsync("draw_start_times", new
            {
                competition = id, day = 2, method = "classic", settings = rows,
                group_methods = new Dictionary<string, string> { ["Ч21"] = "pursuit" },
            }));
            Assert.Contains("must be one of", await McpKit.ErrorAsync("draw_start_times", new
            {
                competition = id, day = 2, method = "classic", settings = rows,
                group_methods = new Dictionary<string, string> { ["Ч21"] = "lottery" },
            }));
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task ClockOffsets_AreReadable_AndSaveSettingsPointsToTheirTool()
    {
        var c = await McpKit.CompetitionAsync("mcpclock");
        var id = c.Summary.Identifier;
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            await McpKit.CallAsync("set_clock_offsets", new { competition = id, start = "+0:00:10", controls = new[] { "31=-0:00:05" } });
            var read = await McpKit.CallAsync("get_settings", new { kind = "clock_offsets", day = 1 });
            var settings = read.GetProperty("settings");
            Assert.Equal("+0:00:10", settings.GetProperty("start").GetString());
            Assert.Equal("-0:00:05", settings.GetProperty("controls").GetProperty("31").GetString());
            Assert.Contains("raw", read.GetProperty("note").GetString());
            var (_, rows) = await McpKit.QueryAsync("select clock_offsets from days where day = 1");
            Assert.Contains("start +0:00:10", rows.Single()[0].GetString());
            Assert.Contains("set_clock_offsets", await McpKit.ErrorAsync("save_settings", new { competition = id, kind = "clock_offsets", patch = new { start = "1" } }));
        }
        finally
        {
            await McpKit.CallAsync("set_clock_offsets", new { competition = id, start = "", finish = "", controls = Array.Empty<string>() });
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task Readiness_ClockOffsetsReminder_IsInfo_NotAProblem()
    {
        var c = await McpKit.CompetitionAsync("mcpinfo");
        var id = c.Summary.Identifier;
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var plain = (await McpKit.CallAsync("get_report", new { kind = "readiness", day = 1 })).GetProperty("data");
            await McpKit.CallAsync("set_clock_offsets", new { competition = id, start = "+0:00:10" });
            var report = (await McpKit.CallAsync("get_report", new { kind = "readiness", day = 1 })).GetProperty("data");
            var reminder = report.GetProperty("issues").EnumerateArray().Single(i => i.GetProperty("severity").GetString() == "info");
            Assert.Equal("clock_offsets_active", reminder.GetProperty("kind").GetString());
            Assert.True(reminder.GetProperty("text").GetString()!.Length > 0);
            Assert.Equal(1, report.GetProperty("infos").GetInt32());
            // The reminder changes no problem count.
            Assert.Equal(plain.GetProperty("errors").GetInt32(), report.GetProperty("errors").GetInt32());
            Assert.Equal(plain.GetProperty("warnings").GetInt32(), report.GetProperty("warnings").GetInt32());
            Assert.Equal(report.GetProperty("errors").GetInt32() + report.GetProperty("warnings").GetInt32(), report.GetProperty("problems").GetInt32());

            var dashboard = (await McpKit.CallAsync("get_report", new { kind = "dashboard", day = 1 })).GetProperty("data");
            Assert.Equal(1, dashboard.GetProperty("readiness_infos").GetInt32());
            Assert.Equal(dashboard.GetProperty("readiness_errors").GetInt32() + dashboard.GetProperty("readiness_warnings").GetInt32(),
                dashboard.GetProperty("readiness_problems").GetInt32());
        }
        finally
        {
            await McpKit.CallAsync("set_clock_offsets", new { competition = id, start = "", finish = "", controls = Array.Empty<string>() });
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task NeutralLegs_AreReadableAndInTheGroupsTable()
    {
        var c = await McpKit.CompetitionAsync("mcpneutral");
        var id = c.Summary.Identifier;
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            await McpKit.CallAsync("set_neutral_legs", new { competition = id, group = "Ч21", legs = new[] { "31>32" } });
            var read = await McpKit.CallAsync("get_settings", new { kind = "neutral_legs", day = 1 });
            var group = read.GetProperty("settings").EnumerateArray().Single();
            Assert.Equal("Ч21", group.GetProperty("group").GetString());
            Assert.Equal("31>32", group.GetProperty("legs")[0].GetString());
            var (_, rows) = await McpKit.QueryAsync("select neutral_legs from groups where group_name = 'Ч21' and day = 1");
            Assert.Equal("31>32", rows.Single()[0].GetString());

            // With a limit: seconds or m:ss, read back in seconds.
            await McpKit.CallAsync("set_neutral_legs", new { competition = id, group = "Ч21", legs = new[] { "31>32@1:00" } });
            read = await McpKit.CallAsync("get_settings", new { kind = "neutral_legs", day = 1 });
            Assert.Equal("31>32@60", read.GetProperty("settings")[0].GetProperty("legs")[0].GetString());
            Assert.Contains("limit", await McpKit.ErrorAsync("set_neutral_legs", new { competition = id, group = "Ч21", legs = new[] { "31>32@0" } }));
        }
        finally
        {
            await McpKit.CallAsync("set_neutral_legs", new { competition = id, group = "Ч21", legs = Array.Empty<string>() });
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task GroupOrder_IsSetWithUpsertGroupsAndUndone()
    {
        var c = await McpKit.CompetitionAsync("mcporder");
        var id = c.Summary.Identifier;
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            async Task<List<string>> Names() => (await McpKit.Editor.GetGroupDayRowsAsync()).OrderBy(g => g.Order).Select(g => g.Name).ToList();
            Assert.Equal(["Ч21", "Ж21"], await Names());
            await McpKit.CallAsync("upsert_groups", new { competition = id, order = new[] { "Ж21" } });
            Assert.Equal(["Ж21", "Ч21"], await Names());
            Assert.Contains("no group", await McpKit.ErrorAsync("upsert_groups", new { competition = id, order = new[] { "Нема" } }));
            await McpKit.CallAsync("undo", new { });
            Assert.Equal(["Ч21", "Ж21"], await Names());
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task Backups_AreReadAndACopyIsMadeNow()
    {
        var c = await McpKit.CompetitionAsync("mcpbackup");
        var id = c.Summary.Identifier;
        var folder = Path.Combine(Path.GetTempPath(), "opyx-mcp-backup-" + Guid.NewGuid().ToString("N"));
        var app = McpKit.Sp.GetRequiredService<IAppSettingsService>();
        var settings = new AutoBackupSettings { Folder = folder, Enabled = false };
        await app.SaveAutoBackupSettingsAsync(settings);
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var before = await McpKit.CallAsync("get_backups", new { });
            Assert.False(before.GetProperty("enabled").GetBoolean());
            Assert.Equal(0, before.GetProperty("copy_count").GetInt32());

            var engine = McpKit.Sp.GetRequiredService<AutoBackupEngine>();
            McpKit.Ui.BackupNow = ct => engine.BackupAsync(c.Folder, settings.Normalized(), BackupKind.Manual, null, ct).ContinueWith(t => (BackupOutcome?)t.Result, ct);
            var made = await McpKit.CallAsync("backup_now", new { competition = id });
            Assert.Equal("manual", made.GetProperty("result").GetProperty("mark").GetString());
            Assert.Empty(McpKit.Ui.Requests);  // a file only: no confirmation

            var after = await McpKit.CallAsync("get_backups", new { });
            Assert.Equal(1, after.GetProperty("copy_count").GetInt32());
            Assert.Equal("manual", after.GetProperty("copies")[0].GetProperty("mark").GetString());
            Assert.True(after.GetProperty("copies")[0].GetProperty("size_bytes").GetInt64() > 0);
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
            await app.SaveAutoBackupSettingsAsync(new AutoBackupSettings());
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task BackupNow_WithoutAFolder_SaysWhereToChooseIt()
    {
        var c = await McpKit.CompetitionAsync("mcpbackupnone");
        await McpKit.Sp.GetRequiredService<IAppSettingsService>().SaveAutoBackupSettingsAsync(new AutoBackupSettings());
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            Assert.Contains("Резервні копії", await McpKit.ErrorAsync("backup_now", new { competition = c.Summary.Identifier }));
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task ReadOnlyMode_ListsTheBackupAndLogReads_NotBackupNow()
    {
        McpKit.Runtime.SetMode(McpMode.ReadOnly);
        var names = McpKit.Dispatcher.ListedTools().Select(t => t.Name).ToList();
        Assert.Contains("get_backups", names);
        Assert.Contains("get_action_log", names);
        Assert.DoesNotContain("backup_now", names);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ActionLog_ShowsTheAssistantsOwnChange()
    {
        var c = await McpKit.CompetitionAsync("mcplog");
        var id = c.Summary.Identifier;
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            await McpKit.CallAsync("update_participants", new
            {
                competition = id, changes = new[] { new { participant = "1", fields = new { note = "з журналу" } } },
            });
            var log = await McpKit.CallAsync("get_action_log", new { limit = 20 });
            Assert.True(log.GetProperty("count").GetInt32() > 0);
            Assert.Contains(log.GetProperty("entries").EnumerateArray(), e => e.GetProperty("origin").GetString()!.EndsWith("mcp", StringComparison.Ordinal));
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    private static string TempXml(string name, string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"opyx-{Guid.NewGuid():N}-{name}");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public async Task IofClassListAndOrganisationList_ImportThroughAPlan()
    {
        var c = await McpKit.CompetitionAsync("mcpiflists");
        var id = c.Summary.Identifier;
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var classes = TempXml("classes.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ClassList xmlns=\"http://www.orienteering.org/datastandard/3.0\" iofVersion=\"3.0\">" +
                "<Class><Name>Ч35</Name></Class><Class><Name>Ч21</Name></Class></ClassList>");
            var inspected = await McpKit.CallAsync("inspect_file", new { path = classes });
            Assert.Equal("iof_classes", inspected.GetProperty("details").GetProperty("import_kind").GetString());
            var preview = await McpKit.CallAsync("import_file", new { competition = id, kind = "iof_classes", path = classes });
            Assert.Equal(2, preview.GetProperty("preview").GetProperty("classes").GetInt32());
            Assert.DoesNotContain(await McpKit.Editor.GetGroupDayRowsAsync(), g => g.Name == "Ч35");
            await McpKit.CallAsync("apply_plan", new { plan_id = preview.GetProperty("plan_id").GetString() });
            Assert.Contains(await McpKit.Editor.GetGroupDayRowsAsync(), g => g.Name == "Ч35");

            var orgs = TempXml("orgs.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><OrganisationList xmlns=\"http://www.orienteering.org/datastandard/3.0\" iofVersion=\"3.0\">" +
                "<Organisation type=\"Club\"><Name>Новий клуб МСР</Name></Organisation><Organisation type=\"NationalRegion\"><Name>Нова область МСР</Name></Organisation></OrganisationList>");
            var orgPreview = await McpKit.CallAsync("import_file", new { competition = id, kind = "iof_organisations", path = orgs });
            Assert.Equal(1, orgPreview.GetProperty("preview").GetProperty("clubs_added").GetInt32());
            Assert.Equal(1, orgPreview.GetProperty("preview").GetProperty("regions_added").GetInt32());
            await McpKit.CallAsync("apply_plan", new { plan_id = orgPreview.GetProperty("plan_id").GetString() });
            Assert.Contains(await McpKit.Editor.GetClubsAsync(), x => x.Name == "Новий клуб МСР");
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }

    [Fact]
    public async Task TeamStandingsSettings_AreReadable()
    {
        var c = await McpKit.CompetitionAsync("mcpteamset");
        var read = await McpKit.CallAsync("get_settings", new { kind = "team_standings", competition = c.Summary.Identifier });
        Assert.Equal("team_standings", read.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task ExportOfIofCourses_WritesTheFile()
    {
        var c = await McpKit.CompetitionAsync("mcpexpcourses");
        McpKit.Runtime.SetMode(McpMode.AutoChanges);
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "opyx-mcp-exp-" + Guid.NewGuid().ToString("N"));
            var done = await McpKit.CallAsync("export", new { competition = c.Summary.Identifier, kind = "iof_courses", folder });
            var path = done.GetProperty("result").GetProperty("path").GetString()!;
            Assert.EndsWith(".xml", path);
            Assert.Contains("CourseData", File.ReadAllText(path));
            Directory.Delete(folder, true);
        }
        finally
        {
            McpKit.Runtime.SetMode(McpMode.ReadOnly);
        }
    }
}
