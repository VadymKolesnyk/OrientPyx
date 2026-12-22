using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Persistence;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The rogaine rules (Правила, розд. XII; Додаток 90): a 24-hour race with the start from the protocol, «МСУ» of a team
/// event, the controls marked as the team's in the splits, and the group names of Додаток 21.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RogaineRulesTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    private static async Task<CompetitionBuilder> BuildAsync(string id, int limitHours, int points = 50, DisciplineId? discipline = null)
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next(id), discipline: discipline ?? DisciplineId.Rogaine);
        foreach (var cp in await c.AddControlsAsync(1, "31", "42"))
        {
            cp.Points = points;
            await Store.UpdateControlPointAsync(c.Folder, cp);
        }
        await c.AddGroupAsync("ЧО", "31 42", s => s.TimeLimitSeconds = limitHours * 3600);
        return c;
    }

    // Finishes of the next day: 11:50 in time, 12:20 = 20 min late (−20), 12:40 = past the 30 min window.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A24HourRace_IsTimedAcrossMidnight(bool chipStart)
    {
        var c = await BuildAsync("rog24", 24);
        var n = 1;
        foreach (var (team, finish) in new[] { ("Early", T(35, 50)), ("Late", T(36, 20)), ("Over", T(36, 40)) })
            for (var k = 1; k <= 2; k++, n++)
            {
                await c.AddRunnerAsync(team + k, $"{n}", $"{1000 + n}", "ЧО", T(12, 0), team: team);
                await c.AddReadoutAsync(1, $"{1000 + n}", "31 42", chipStart ? T(12, 0) : null, finish);
                // Punches of the whole race, not of its last half hour.
                await SetPunchesAsync(c, $"{1000 + n}", ("31", T(12, 40)), ("42", T(30, 0)));
            }

        var r = await c.ResultsAsync();
        Assert.Equal((FinishStatus.Ok, (TimeSpan?)T(23, 50), (int?)100, (int?)1),
            (r["Early1"].Status, r["Early1"].ResultTime, r["Early1"].Score, r["Early1"].Place));
        Assert.Equal((FinishStatus.Ok, (TimeSpan?)T(24, 20), (int?)80, (int?)2),
            (r["Late1"].Status, r["Late1"].ResultTime, r["Late1"].Score, r["Late1"].Place));
        Assert.Equal("24:20:00", ShownTime.Result(r["Late1"].ResultTime));
        Assert.Equal(FinishStatus.Ovt, r["Over1"].Status);
        Assert.Null(r["Over1"].Place);

        // The splits run from the same start.
        var readouts = await Store.GetFinishReadoutsAsync(c.Folder, c.Day(1).Id);
        var view = await Editor.GetFinishSplitsAsync(readouts.Single(x => x.ChipNumber == "1001").Id);
        Assert.Equal(T(23, 50), view!.Passage[^1].Elapsed);
    }

    [Fact]
    public async Task ALongRace_IgnoresPunchesLeftOnTheChipFromTheDayBefore()
    {
        var c = await BuildAsync("rogold", 24);
        await c.AddRunnerAsync("A", "1", "1001", "ЧО", T(12, 0), team: "A");
        await c.AddReadoutAsync(1, "1001", "31 42", null, T(26, 0));
        await SetPunchesAsync(c, "1001", ("99", T(-9, 0)), ("31", T(12, 40)), ("42", T(25, 0)));

        Assert.Equal(T(14, 0), (await c.ResultsAsync())["A"].ResultTime);
    }

    [Fact]
    public async Task ANightRace_StartsOnTheDayBeforeItsFinish()
    {
        var c = await BuildAsync("night", 2, discipline: DisciplineId.SetCourse);
        await c.AddRunnerAsync("Night", "1", "1001", "ЧО", T(23, 50));
        await c.AddReadoutAsync(1, "1001", "31 42", null, T(24, 30));
        await c.AddRunnerAsync("Evening", "2", "1002", "ЧО", T(22, 0));
        await c.AddReadoutAsync(1, "1002", "31 42", null, T(22, 45));

        var r = await c.ResultsAsync();
        Assert.Equal(T(0, 40), r["Night"].ResultTime);
        Assert.Equal(T(0, 45), r["Evening"].ResultTime);
    }

    // «не менше шести областей … у командних спортивних змаганнях» — eight are for the individual events.
    [Theory]
    [InlineData(6, "МСУ")]
    [InlineData(5, "КМСУ")]
    public async Task Master_NeedsTheRegionsOfATeamEvent(int regions, string expected)
    {
        var c = await BuildAsync("rogmsu", 3);
        await c.UpdateGroupSettingsAsync("ЧО", 1, s => { s.RankLevel = GroupRankLevel.Adult; s.MasterCount = 1; });
        var ids = new List<Guid>();
        for (var i = 0; i < regions; i++)
        {
            var region = new Region { Name = $"Область {i}" };
            await Store.AddRegionAsync(c.Folder, region);
            ids.Add(region.Id);
        }
        for (var i = 0; i < 8; i++)
        {
            await c.AddRunnerAsync($"R{i}", $"{i + 1}", $"{1001 + i}", "ЧО", T(10, 0),
                p => { p.Rank = "МСУ"; p.RegionId = ids[i % regions]; }, team: $"Team{i / 2}");
            await c.AddReadoutAsync(1, $"{1001 + i}", "31 42", T(10, 0), T(11, i / 2));
        }

        Assert.Equal(expected, (await c.ResultsAsync())["R0"].AwardedRank);
    }

    [Fact]
    public async Task TheSplitsMarkTheControlsTheTeamScored_WithoutTheOutOfCompetitionMember()
    {
        var c = await BuildAsync("rogsplit", 3);
        await c.AddRunnerAsync("A", "1", "1001", "ЧО", T(10, 0), team: "T");
        await c.AddRunnerAsync("B", "2", "1002", "ЧО", T(10, 0), team: "T");
        await c.AddRunnerAsync("Guest", "3", "1003", "ЧО", T(10, 0), team: "T", configureDay: d => d.OutOfCompetition = true);
        await c.AddReadoutAsync(1, "1001", "31 42", T(10, 0), T(11, 0));
        await c.AddReadoutAsync(1, "1002", "31 42", T(10, 0), T(11, 0));
        await c.AddReadoutAsync(1, "1003", "31", T(10, 0), T(11, 0));

        Assert.Equal(100, (await c.ResultsAsync())["A"].Score);
        var data = await Editor.GetDaySplitsExportDataAsync(c.Day(1).Id);
        var row = data.Groups.SelectMany(g => g.Rows).Single(x => x.FullName == "A");
        Assert.Equal(["31", "42"], row.Splits!.Passage.Where(p => p.CountsForTeam).Select(p => p.Code));
    }

    [Theory]
    [InlineData("Ч23", 2003, null)]
    [InlineData("Ж 23", 2003, null)]
    [InlineData("Ч 20", 2006, null)]
    [InlineData("Ч45", null, 1981)]
    [InlineData("ЧО", null, null)]
    public void AgeWindow_OfTheRogaineGroups(string name, int? min, int? max) =>
        Assert.Equal((min, max), Group.DeriveAgeWindow(name, 2026));

    [Theory]
    [InlineData("Ч", GroupSex.Male)]
    [InlineData("Ж", GroupSex.Female)]
    [InlineData("ЧО", GroupSex.Male)]
    [InlineData("Ч О", GroupSex.Male)]
    [InlineData("ЖО", GroupSex.Female)]
    [InlineData("Ж О", GroupSex.Female)]
    [InlineData("W", null)]
    [InlineData("WO", null)]
    [InlineData("Ч 23", GroupSex.Male)]
    [InlineData("МІКС О", GroupSex.Mixed)]
    [InlineData("Чемпіони", null)]
    [InlineData("Ж клас", null)]
    [InlineData("Open", null)]
    public void GroupName_ReadsTheNamesOfTheRules(string name, GroupSex? sex) =>
        Assert.Equal(sex, GroupName.Parse(name).Sex);

    // «Інтервал відмітки»: the members punch control 31 together and 42 `gap` seconds apart.
    [Theory]
    [InlineData(null, 60, 100)]
    [InlineData(null, 61, 50)]
    [InlineData(0, 600, 100)]       // 0 = not checked
    [InlineData(120, 61, 100)]      // the group's own
    [InlineData(30, 31, 50)]
    public async Task AControlPunchedTooFarApart_DoesNotScoreForTheTeam(int? interval, int gap, int score)
    {
        var c = await BuildAsync("rogint", 3);
        await c.UpdateGroupSettingsAsync("ЧО", 1, s => s.PunchIntervalSeconds = interval);
        await PairAsync(c, ("31", T(10, 20)), ("42", T(10, 40)), ("31", T(10, 20)), ("42", T(10, 40, 0) + TimeSpan.FromSeconds(gap)));

        Assert.Equal(score, (await c.ResultsAsync())["A"].Score);

        // The read-out panel and the exported splits mark the same controls, and say why the other does not count.
        var readouts = await Store.GetFinishReadoutsAsync(c.Folder, c.Day(1).Id);
        var view = await Editor.GetFinishSplitsAsync(readouts.Single(x => x.ChipNumber == "1001").Id);
        var data = await Editor.GetDaySplitsExportDataAsync(c.Day(1).Id);
        foreach (var splits in new[] { view!, data.Groups.SelectMany(g => g.Rows).Single(x => x.FullName == "A").Splits })
        {
            var control = splits.Passage.Single(p => p.Code == "42");
            Assert.Equal(score == 100, control.CountsForTeam);
            Assert.Equal(score == 100 ? null : TimeSpan.FromSeconds(gap), control.TeamGap?.Gap);
            Assert.Equal(control.TeamGap, splits.Expected.Single(e => e.Code == "42").TeamGap);
        }
    }

    [Fact]
    public async Task TheInterval_TakesTheBestPunches_AndSkipsWhatItCannotCheck()
    {
        var c = await BuildAsync("rogint2", 3);
        await c.UpdateGroupSettingsAsync("ЧО", 1, s => s.PunchIntervalSeconds = null);
        // 31: A came early, and punched again when B arrived. 42: B's chip kept no time.
        await PairAsync(c, ("31", T(10, 20)), ("42", T(10, 40)), ("31", T(10, 30)), ("42", null), again: ("31", T(10, 29, 30)));
        Assert.Equal(100, (await c.ResultsAsync())["A"].Score);
    }

    [Theory]
    [InlineData(40, 100)]
    [InlineData(80, 0)]    // each next one is within a minute, the first and the last are not
    public void TheInterval_IsBetweenTheFirstAndTheLastOfThree(int last, int scored)
    {
        var at = new DateTimeOffset(2026, 6, 6, 12, 0, 0, TimeSpan.FromHours(3));
        Dictionary<string, List<DateTimeOffset?>> Member(int seconds) => new() { ["31"] = [at.AddSeconds(seconds)] };
        var (controls, tooFar) = BusinessLogic.Services.Results.TeamControls.Of(
            [Member(0), Member(40), Member(last)], TimeSpan.FromMinutes(1));
        Assert.Equal((scored > 0 ? 1 : 0, scored > 0 ? 0 : 1), (controls.Count, tooFar.Count));
    }

    [Fact]
    public async Task TheIntervalStaysOff_InTheRogaineGroupsOfAnOldCompetition()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "migrate-interval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new DbContextOptionsBuilder<EventDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "event.db")};Pooling=False").Options;
        var (rogaineDay, otherDay) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new EventDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261220085125_HandicapGap");
            db.Days.Add(new EventDay { Id = rogaineDay, Number = 1, DefaultDiscipline = DisciplineId.Rogaine });
            db.Days.Add(new EventDay { Id = otherDay, Number = 2, DefaultDiscipline = DisciplineId.SetCourse });
            await db.SaveChangesAsync();
            foreach (var (day, discipline, order) in new (Guid, string?, int)[]
                     { (rogaineDay, null, 1), (rogaineDay, "SetCourse", 2), (otherDay, null, 3), (otherDay, "Rogaine", 4), (otherDay, "own.format", 5) })
            {
                var text = discipline is null ? "NULL" : $"'{discipline}'";
                await db.Database.ExecuteSqlRawAsync($$"""
                    INSERT INTO "GroupDaySettings" ("Id", "EventDayId", "GroupId", "Order", "CourseOrder", "DisciplineOverride", "CourseSetter",
                        "CourseSetterCategory", "RankLevel", "RestartTimesJson", "RestartRanking", "CourseAssignmentMode", "TeamCourseSet", "NeutralLegs", "CreatedAt")
                    VALUES ({0}, {1}, {2}, {3}, '', {{text}}, '', '', 'None', '', 'AfterClean', 'Group', '', '', '2026-03-01 10:00:00+02:00');
                    """, Guid.NewGuid(), day, Guid.NewGuid(), order);
            }
        }
        await using (var db = new EventDbContext(options))
        {
            await db.Database.MigrateAsync();
            var after = await db.GroupDaySettings.OrderBy(s => s.Order).Select(s => s.PunchIntervalSeconds).ToListAsync();
            Assert.Equal([0, null, null, 0, 0], after);
        }
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task PointsFromCodes_FillTheBlanks_OrOverwriteAll()
    {
        Assert.Null(ControlPoint.PointsFromCode("9", ControlPointType.Regular));
        Assert.Null(ControlPoint.PointsFromCode("A31", ControlPointType.Regular));
        Assert.Null(ControlPoint.PointsFromCode("100", ControlPointType.Start));

        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("rogcode"), discipline: DisciplineId.Rogaine);
        await c.AddControlsAsync(1, "35", "107", "42");
        await c.SelectAsync();
        var own = (await Editor.GetControlPointsAsync()).Single(p => p.Code == "42");
        own.Points = 50;
        await Editor.UpdateControlPointAsync(own);
        async Task<int?[]> PointsAsync() => (await Editor.GetControlPointsAsync())
            .Where(p => p.Type == ControlPointType.Regular).OrderBy(p => p.Code.Length).ThenBy(p => p.Code).Select(p => p.Points).ToArray();

        Assert.Equal(2, await Editor.SetControlPointPointsFromCodesAsync(overwrite: false));
        Assert.Equal([3, 50, 10], await PointsAsync());
        Assert.Equal(1, await Editor.SetControlPointPointsFromCodesAsync(overwrite: true));
        Assert.Equal([3, 4, 10], await PointsAsync());
    }

    // Two members of one team, each with the given punches.
    private static async Task PairAsync(CompetitionBuilder c, (string, TimeSpan?) a1, (string, TimeSpan?) a2,
        (string, TimeSpan?) b1, (string, TimeSpan?) b2, (string, TimeSpan?)? again = null)
    {
        await c.AddRunnerAsync("A", "1", "1001", "ЧО", T(10, 0), team: "T");
        await c.AddRunnerAsync("B", "2", "1002", "ЧО", T(10, 0), team: "T");
        await c.AddReadoutAsync(1, "1001", "31 42", T(10, 0), T(11, 0));
        await c.AddReadoutAsync(1, "1002", "31 42", T(10, 0), T(11, 0));
        await SetPunchesAsync(c, "1001", again is { } more ? [a1, more, a2] : [a1, a2]);
        await SetPunchesAsync(c, "1002", b1, b2);
    }

    private static async Task SetPunchesAsync(CompetitionBuilder c, string chip, params (string Code, TimeSpan? At)[] punches)
    {
        var readout = (await Store.GetFinishReadoutsAsync(c.Folder, c.Day(1).Id)).Single(r => r.ChipNumber == chip);
        readout.Punches = string.Join(' ', punches.Select(p => p.Code));
        readout.PunchTimes = string.Join(',', punches.Select(p => p.At is { } at ? $"{p.Code}@{(c.Date + at).UtcTicks}" : $"{p.Code}@-"));
        await Store.UpdateFinishReadoutAsync(c.Folder, readout);
    }
}
