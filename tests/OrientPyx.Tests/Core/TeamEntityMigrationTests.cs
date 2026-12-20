using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The migration «TeamEntity»: relay teams become the one team entity, and the competition-level rogaine team name
/// becomes a team of each rogaine day — grouped the way the results grouped it (same group, names equal as
/// <c>TextKey</c> sees them); a name used on no rogaine day goes to the additional field «Команда (текст)».
/// </summary>
public sealed class TeamEntityMigrationTests
{
    // EF keeps a Guid as upper-case text; a raw Guid parameter would bind as a blob.
    private static string Text(Guid id) => id.ToString("D").ToUpperInvariant();

    [Fact]
    public async Task RogaineNamesBecomeTeamsOfTheDay_AndRelayTeamsStay()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "migrate-teams-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new DbContextOptionsBuilder<EventDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "event.db")};Pooling=False")
            .Options;

        Guid day1 = Guid.NewGuid(), day2 = Guid.NewGuid();
        Guid g1 = Guid.NewGuid(), g2 = Guid.NewGuid(), g3 = Guid.NewGuid();
        var relayTeam = Guid.NewGuid();
        var people = new Dictionary<string, Guid>();
        var links = new Dictionary<(string, int), Guid>();

        await using (var db = new EventDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261218231635_MopSettings");

            async Task Day(Guid id, int number, string discipline) => await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "Days" ("Id", "CreatedAt", "DefaultDiscipline", "IsLocked", "Number", "Venue")
                VALUES ({0}, '2026-12-01 00:00:00+00:00', {1}, 0, {2}, '');
                """, Text(id), discipline, number);
            async Task Settings(Guid day, Guid group, string? discipline) => await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "GroupDaySettings" ("Id", "CourseAssignmentMode", "CourseOrder", "CourseSetter",
                    "CourseSetterCategory", "CreatedAt", "DisciplineOverride", "EventDayId", "GroupId", "Order", "RankLevel",
                    "RestartRanking", "RestartTimesJson", "TeamCourseSet")
                VALUES ({0}, 'Group', '', '', '', '2026-12-01 00:00:00+00:00', NULLIF({1}, ''), {2}, {3}, 0, 'None', 'AfterClean', '', '');
                """, Text(Guid.NewGuid()), discipline ?? "", Text(day), Text(group));
            async Task Person(string name, string team)
            {
                var id = Guid.NewGuid();
                people[name] = id;
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "Participants" ("Id", "CheckedIn", "Coach", "CreatedAt", "FsouCode", "FullName", "IsFsouMember",
                        "Note", "Number", "Payment", "PaysRaisedFee", "Rank", "Representative", "SportsSociety", "Team")
                    VALUES ({0}, 0, '', '2026-12-01 00:00:00+00:00', '', {1}, 0, '', '', '', 0, '', '', '', {2});
                    """, Text(id), name, team);
            }
            async Task Link(string name, Guid day, int dayNumber, Guid? group, int order, Guid? team = null, int? leg = null)
            {
                var id = Guid.NewGuid();
                links[(name, dayNumber)] = id;
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "ParticipantDays" ("Id", "Chip", "CreatedAt", "EventDayId", "GroupId", "Leg", "Order",
                        "OutOfCompetition", "ParticipantId", "Payment", "PaysRaisedFee", "RelayTeamId")
                    VALUES ({0}, '', '2026-12-01 00:00:00+00:00', {1}, NULLIF({2}, ''), NULLIF({3}, 0), {4}, 0, {5}, '', 0, NULLIF({6}, ''));
                    """, Text(id), Text(day), group is { } g ? Text(g) : "", leg ?? 0, order,
                    Text(people[name]), team is { } t ? Text(t) : "");
            }

            // Day 1 is a rogaine day; its group G2 runs a set course. Day 2 runs set courses; its group G2 a rogaine and G3 a relay.
            await Day(day1, 1, "Rogaine");
            await Day(day2, 2, "SetCourse");
            await Settings(day1, g1, null);
            await Settings(day1, g2, "SetCourse");
            await Settings(day2, g2, "Rogaine");
            await Settings(day2, g3, "Relay");
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "RelayTeams" ("Id", "EventDayId", "GroupId", "Number", "Name", "OutOfCompetition", "CourseSet", "CreatedAt")
                VALUES ({0}, {1}, {2}, 101, 'Естафетна', 0, '', '2026-12-01 00:00:00+00:00');
                """, Text(relayTeam), Text(day2), Text(g3));

            await Person("Іваненко", "Альфа");
            await Person("Петренко", " альфа  ");
            await Person("Сидоренко", "AЛЬФА");        // a Latin «A» typed first
            await Person("Коваль", "Бета");
            await Person("Бондар", "");
            await Person("Шевчук", "Альфа");          // only in a set-course group
            await Person("Мельник", "Гамма");         // only on the set-course day
            await Person("Ткаченко", "Бета");         // set course on day 1, rogaine on day 2
            await Person("Естафетник", "");

            await Link("Іваненко", day1, 1, g1, 1);
            await Link("Петренко", day1, 1, g1, 2);
            await Link("Сидоренко", day1, 1, g1, 3);
            await Link("Коваль", day1, 1, g1, 4);
            await Link("Бондар", day1, 1, g1, 5);
            await Link("Шевчук", day1, 1, g2, 6);
            await Link("Ткаченко", day1, 1, g2, 7);
            await Link("Іваненко", day2, 2, g2, 1);
            await Link("Ткаченко", day2, 2, g2, 2);
            await Link("Мельник", day2, 2, g1, 3);
            await Link("Естафетник", day2, 2, g3, 4, relayTeam, 1);
        }

        await using (var db = new EventDbContext(options))
        {
            await db.Database.MigrateAsync();

            var teams = await db.Teams.AsNoTracking().ToListAsync();
            var days = await db.ParticipantDays.AsNoTracking().ToDictionaryAsync(l => l.Id);
            Guid? TeamOf(string name, int day) => days[links[(name, day)]].TeamId;
            string NameOf(Guid? id) => teams.Single(t => t.Id == id).Name;

            // Day 1, G1: «Альфа» / « альфа  » / «AЛЬФА» are one team, named by its first runner; «Бета» is another.
            var alpha = TeamOf("Іваненко", 1);
            Assert.NotNull(alpha);
            Assert.Equal(alpha, TeamOf("Петренко", 1));
            Assert.Equal(alpha, TeamOf("Сидоренко", 1));
            Assert.Equal("Альфа", NameOf(alpha));
            Assert.NotEqual(alpha, TeamOf("Коваль", 1));
            Assert.Equal("Бета", NameOf(TeamOf("Коваль", 1)));
            Assert.Null(TeamOf("Бондар", 1));
            // A set-course group of the rogaine day forms no team.
            Assert.Null(TeamOf("Шевчук", 1));
            Assert.Null(TeamOf("Ткаченко", 1));
            // Day 2: the rogaine group G2 has its own teams; the set-course group none.
            Assert.Equal("Альфа", NameOf(TeamOf("Іваненко", 2)));
            Assert.NotEqual(alpha, TeamOf("Іваненко", 2));
            Assert.Equal("Бета", NameOf(TeamOf("Ткаченко", 2)));
            Assert.Null(TeamOf("Мельник", 2));
            Assert.All(teams.Where(t => t.Id != relayTeam), t =>
            {
                Assert.Null(t.Number);
                Assert.Matches("^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$", Text(t.Id));
            });
            Assert.Equal(5, teams.Count);
            Assert.All(days.Values.Where(l => l.TeamId != relayTeam), l => Assert.Null(l.Leg));
            Assert.Equal(teams.Single(t => t.Id == alpha).GroupId, g1);
            Assert.Equal(teams.Single(t => t.Id == alpha).EventDayId, day1);

            // The relay team and its runner stay as they were.
            Assert.Equal(101, teams.Single(t => t.Id == relayTeam).Number);
            Assert.Equal(relayTeam, TeamOf("Естафетник", 2));
            Assert.Equal(1, days[links[("Естафетник", 2)]].Leg);

            // Names used on no rogaine day: the additional field.
            var field = await db.CustomFields.AsNoTracking().SingleAsync();
            Assert.Equal(("team-text", "Команда (текст)", "Text", "user"), (field.Key, field.Label, field.Kind, field.Source));
            var values = await db.ParticipantFieldValues.AsNoTracking().ToListAsync();
            Assert.Equal(
                new[] { (people["Мельник"], "Гамма"), (people["Шевчук"], "Альфа") }.OrderBy(v => v.Item1),
                values.Select(v => (v.ParticipantId, v.Value)).OrderBy(v => v.ParticipantId));

            // The participant column is gone.
            await db.Database.OpenConnectionAsync();
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Participants') WHERE name = 'Team';";
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        }

        SqliteConnection.ClearAllPools();
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task NoNamesLeft_CreatesNoField()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "migrate-teams-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new DbContextOptionsBuilder<EventDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "event.db")};Pooling=False")
            .Options;
        await using (var db = new EventDbContext(options))
            await db.Database.MigrateAsync();
        await using (var db = new EventDbContext(options))
        {
            Assert.Empty(await db.CustomFields.ToListAsync());
            Assert.Empty(await db.Teams.ToListAsync());
        }
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }
}
