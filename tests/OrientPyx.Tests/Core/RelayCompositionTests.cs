using Microsoft.Data.Sqlite;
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
using OrientPyx.DataAccess.Persistence.Migrations.Event;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// Veterans' relays: «Ж135» is a minimum sum of ages, not an age window; the team's
/// composition by sum of ages and by sex on «Команди» and in the day readiness check; the migration of existing groups.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RelayCompositionTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static RelayCompositionMember W(int? year) => new(Sex.Female, year);
    private static RelayCompositionMember M(int? year) => new(Sex.Male, year);

    [Fact]
    public void Check_SumOfAgesAndSex()
    {
        // 46 + 41 + 36 = 123 < 135.
        var low = RelayComposition.Check("Ж135", 135, 2026, [W(1980), W(1985), W(1990)])!;
        Assert.Equal((123, true, true), (low.AgeSum, low.AgeSumTooLow, low.IsBroken));
        Assert.False(RelayComposition.Check("Ж135", 135, 2026, [W(1950), W(1960), W(1970)])!.IsBroken);

        // A birth year unknown: no sum, nothing judged.
        var unknown = RelayComposition.Check("Ж135", 135, 2026, [W(1950), W(null)])!;
        Assert.Equal((null, true, false), (unknown.AgeSum, unknown.AgeSumUnknown, unknown.IsBroken));

        // A mixed team needs a woman — judged only when every runner's sex is known.
        Assert.True(RelayComposition.Check("МІКС 105", null, 2026, [M(1970), M(1970)])!.NoWoman);
        Assert.False(RelayComposition.Check("MIX105", null, 2026, [M(1970), new RelayCompositionMember(null, 1970)])!.NoWoman);
        Assert.False(RelayComposition.Check("МІКС12", null, 2026, [M(2014), W(2015)])!.IsBroken);

        // A women's team only women; a men's team takes anyone and, without a minimum, asks nothing.
        Assert.True(RelayComposition.Check("Ж21", null, 2026, [W(1990), M(1990)])!.HasMan);
        Assert.Null(RelayComposition.Check("Ч21", null, 2026, [W(1990)]));
        Assert.Null(RelayComposition.Check("OPEN", null, 2026, [M(1990)]));
        Assert.False(RelayComposition.Check("Ч165", 165, 2026, [W(1960), M(1960), M(1960)])!.IsBroken);
    }

    [Theory]
    [InlineData("Ж135", null, null, 135)]
    [InlineData("МІКС 165", null, null, 165)]
    [InlineData("Ч35", null, 1991, null)]
    [InlineData("Ж16", 2010, null, null)]
    [InlineData("Ж21Е", null, null, null)]
    public void Name_GivesAnAgeWindowOrAMinimumSum(string name, int? min, int? max, int? sum)
    {
        Assert.Equal((min, max), Group.DeriveAgeWindow(name, 2026));
        Assert.Equal(sum, Group.DeriveMinAgeSum(name));
    }

    [Fact]
    public async Task VeteransRelay_OnTeamsAndInTheReadinessCheck()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("vetrelay"), discipline: DisciplineId.Relay);
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ж135", "31", s => s.LegCount = 3);
        await c.AddGroupAsync("МІКС 105", "31", s => s.LegCount = 2);
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();

        // A group created on «Групи»: the minimum from the name and no age window (formerly «135 years old» — all red).
        var created = await editor.AddGroupToDayAsync("Ч165");
        Assert.Equal((null, null, 165), (created.MinBirthYear, created.MaxBirthYear, created.MinAgeSum));
        // The groups made before: «Перерахувати вікові вікна» gives them their minimum.
        Assert.Equal(2, await editor.RecalculateGroupAgeWindowsAsync());
        var rows = (await editor.GetGroupDayRowsAsync()).ToDictionary(r => r.Name);
        Assert.Equal((135, 105), (rows["Ж135"].MinAgeSum, rows["МІКС 105"].MinAgeSum));
        // Edited on «Групи»: the next read gives it back.
        await editor.UpdateGroupDayRowAsync(rows["Ж135"] with { MinAgeSum = 130 });
        Assert.Equal(130, (await editor.GetGroupDayRowsAsync()).Single(r => r.Name == "Ж135").MinAgeSum);

        async Task Runner(string name, string group, Sex? sex, int? year) =>
            await c.AddRunnerAsync(name, "", name, group, configure: p =>
            {
                p.Sex = sex;
                p.BirthDate = year is { } y ? new DateTimeOffset(y, 5, 1, 0, 0, 0, TimeSpan.Zero) : null;
            });
        await Runner("A1", "Ж135", Sex.Female, 1980);
        await Runner("A2", "Ж135", Sex.Female, 1985);
        await Runner("A3", "Ж135", Sex.Female, 1990);
        await Runner("B1", "Ж135", Sex.Female, 1950);
        await Runner("B2", "Ж135", Sex.Female, 1960);
        await Runner("B3", "Ж135", Sex.Female, 1970);
        await Runner("C1", "МІКС 105", Sex.Male, 1960);
        await Runner("C2", "МІКС 105", Sex.Male, 1960);
        await Runner("D1", "МІКС 105", Sex.Male, 1960);
        await Runner("D2", "МІКС 105", null, 1960);
        await c.AddRelayTeamAsync("Ж135", 1, "Молодші", 1, ("A1", 1), ("A2", 2), ("A3", 3));
        await c.AddRelayTeamAsync("Ж135", 2, "Старші", 1, ("B1", 1), ("B2", 2), ("B3", 3));
        await c.AddRelayTeamAsync("МІКС 105", 3, "Чоловіки", 1, ("C1", 1), ("C2", 2));
        await c.AddRelayTeamAsync("МІКС 105", 4, "Невідомо", 1, ("D1", 1), ("D2", 2));

        // «Команди»: the «Склад» of each team.
        var teams = (await editor.GetTeamsDataAsync()).Teams.ToDictionary(t => t.Name, t => t.Composition);
        Assert.Equal((123, 130, true), (teams["Молодші"]!.AgeSum, teams["Молодші"]!.MinAgeSum, teams["Молодші"]!.AgeSumTooLow));
        Assert.False(teams["Старші"]!.IsBroken);
        Assert.Equal((132, false, true), (teams["Чоловіки"]!.AgeSum, teams["Чоловіки"]!.AgeSumTooLow, teams["Чоловіки"]!.NoWoman));
        Assert.False(teams["Невідомо"]!.IsBroken);

        // The readiness check: the same two teams, nothing about the age window of «Ж135».
        var issues = (await editor.GetDayReadinessAsync(c.Day(1).Id)).Issues;
        var low = Assert.Single(issues, i => i.Kind == ReadinessKind.RelayAgeSumTooLow);
        Assert.Equal("1", low.Subject);
        Assert.Equal(["123", "130", "Ж135"], low.Args);
        Assert.Equal(ReadinessTarget.RelayTeam, low.Target);
        var noWoman = Assert.Single(issues, i => i.Kind == ReadinessKind.RelayWithoutWoman);
        Assert.Equal("3", noWoman.Subject);
        Assert.Equal(["МІКС 105"], noWoman.Args);
        Assert.DoesNotContain(issues, i => i.Kind is ReadinessKind.BirthYearOutOfGroup or ReadinessKind.SexOutOfGroup);
    }

    [Fact]
    public async Task Migration_TakesTheMinimumFromTheNameAndClearsTheDerivedWindow()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "migrate-agesum-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new DbContextOptionsBuilder<EventDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "event.db")};Pooling=False")
            .Options;
        // name → (min birth year, max birth year, created) before; the competition is of 2026.
        var groups = new (string Name, int? Min, int? Max, int Created)[]
        {
            ("Ж135", null, 2026 - 135, 2026),     // the derived window → cleared
            ("ж135", null, 1960, 2026),           // a window of the user's own → kept
            ("Ч105", null, 2025 - 105, 2025),     // derived in the year the group was made → cleared
            ("МІКС 165", null, null, 2026),
            ("mix200", null, null, 2026),
            ("Ч 105", null, null, 2026),          // a space: the migration does not read it (GroupName.Parse has since learned to)
            ("Д135", null, null, 2026),
            ("Відкрита100", null, null, 2026),
            ("Ж35", null, 2026 - 35, 2026),
            ("Ж21Е", null, null, 2026),
        };
        await using (var db = new EventDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261216230720_TeamStandings");
            db.Competition.Add(new CompetitionInfo { Name = "Тест", StartDate = new DateTimeOffset(2026, 7, 4, 0, 0, 0, TimeSpan.FromHours(3)) });
            await db.SaveChangesAsync();
            static string Sql(int? year) => year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "NULL";
            foreach (var g in groups)
            {
                // The years are this test's own numbers (or NULL — a parameter cannot carry a null here); the rest is bound.
                var sql = $$"""INSERT INTO "Groups" ("Id", "Name", "MinBirthYear", "MaxBirthYear", "CreatedAt") VALUES ({0}, {1}, {{Sql(g.Min)}}, {{Sql(g.Max)}}, {2});""";
                await db.Database.ExecuteSqlRawAsync(sql,
                    Guid.NewGuid().ToString("D").ToUpperInvariant(), g.Name, $"{g.Created}-03-01 10:00:00+02:00");
            }
        }

        await using (var db = new EventDbContext(options))
        {
            await db.Database.MigrateAsync();
            var after = await db.Groups.ToDictionaryAsync(g => g.Name);
            Assert.Equal((135, (int?)null), (after["Ж135"].MinAgeSum, after["Ж135"].MaxBirthYear));
            Assert.Equal((135, (int?)1960), (after["ж135"].MinAgeSum, after["ж135"].MaxBirthYear));
            Assert.Equal((105, (int?)null), (after["Ч105"].MinAgeSum, after["Ч105"].MaxBirthYear));
            Assert.Equal((int?)1991, after["Ж35"].MaxBirthYear);
            // The SQL reads a name as GroupName.Parse did when it was released.
            Assert.Null(after["Ч 105"].MinAgeSum);
            Assert.All(groups.Where(g => g.Name != "Ч 105"), g => Assert.Equal(Group.DeriveMinAgeSum(g.Name), after[g.Name].MinAgeSum));
        }
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }
}
