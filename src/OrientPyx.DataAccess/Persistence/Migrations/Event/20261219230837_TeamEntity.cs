using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.Event
{
    /// <summary>
    /// One team entity for relays and rogaine: <c>RelayTeams</c> → <c>Teams</c>, <c>ParticipantDays.RelayTeamId</c> →
    /// <c>TeamId</c>, and the competition-level rogaine team name (<c>Participants.Team</c>) becomes a team of each day.
    /// <list type="bullet">
    /// <item>Every runner of a rogaine group on a day (the group's own type, else the day's) joins the team of their group
    /// whose name matches theirs — names compared as <c>TextKey</c> does (spaces, invisible characters, case, Cyrillic
    /// look-alikes of Latin letters; a frozen copy below), so the teams are exactly the ones the results formed before.
    /// The team takes the spelling of its first runner (by list order). A runner of such a group with no team name is on
    /// no team (as before: no place).</item>
    /// <item>A participant whose name was used on no rogaine day keeps it in the additional field «Команда (текст)»
    /// (<c>team-text</c>), created only when needed.</item>
    /// </list>
    /// Plugin formats based on rogaine are not recognised here (none ships); their names go to the field too.
    /// </summary>
    public partial class TeamEntity : Migration
    {
        internal const string LegacyFieldKey = "team-text";
        internal const string LegacyFieldLabel = "Команда (текст)";

        private const string Quote = "\"";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameTable(
                name: "RelayTeams",
                newName: "Teams");

            migrationBuilder.RenameIndex(
                name: "IX_RelayTeams_EventDayId_Number",
                table: "Teams",
                newName: "IX_Teams_EventDayId_Number");

            migrationBuilder.RenameColumn(
                name: "RelayTeamId",
                table: "ParticipantDays",
                newName: "TeamId");

            migrationBuilder.RenameIndex(
                name: "IX_ParticipantDays_RelayTeamId_Leg",
                table: "ParticipantDays",
                newName: "IX_ParticipantDays_TeamId_Leg");

            // The runners of rogaine groups, with their team name's matching key.
            migrationBuilder.Sql($"""
                CREATE TEMP TABLE "_RogaineLinks" AS
                SELECT pd."Id" AS "LinkId", pd."EventDayId" AS "DayId", pd."GroupId" AS "GroupId", pd."Order" AS "Ord",
                       p."Id" AS "ParticipantId", trim(p."Team") AS "Name", {Key("p." + Quote + "Team" + Quote)} AS "K"
                FROM "ParticipantDays" pd
                JOIN "Participants" p ON p."Id" = pd."ParticipantId"
                JOIN "Days" d ON d."Id" = pd."EventDayId"
                WHERE pd."GroupId" IS NOT NULL
                  AND COALESCE(NULLIF((SELECT gs."DisciplineOverride" FROM "GroupDaySettings" gs
                                       WHERE gs."EventDayId" = pd."EventDayId" AND gs."GroupId" = pd."GroupId"
                                       LIMIT 1), ''), d."DefaultDiscipline") = 'Rogaine';
                """);

            // One team per (day, group, key). The random id is materialised first: SQLite would evaluate randomblob()
            // again for every reference to it.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "_NewTeams" AS
                SELECT "DayId", "GroupId", "K", "Name", hex(randomblob(16)) AS "H", '' AS "Id"
                FROM (SELECT "DayId", "GroupId", "K", "Name",
                             ROW_NUMBER() OVER (PARTITION BY "DayId", "GroupId", "K" ORDER BY "Ord", "LinkId") AS "Rn"
                      FROM "_RogaineLinks" WHERE "K" <> '')
                WHERE "Rn" = 1;
                """);
            migrationBuilder.Sql("""
                UPDATE "_NewTeams" SET "Id" = substr("H", 1, 8) || '-' || substr("H", 9, 4) || '-' || substr("H", 13, 4)
                    || '-' || substr("H", 17, 4) || '-' || substr("H", 21, 12);
                """);
            migrationBuilder.Sql("""
                INSERT INTO "Teams" ("Id", "EventDayId", "GroupId", "Number", "Name", "ClubId", "RegionId",
                                     "OutOfCompetition", "StatusOverride", "CourseSet", "CreatedAt")
                SELECT "Id", "DayId", "GroupId", NULL, "Name", NULL, NULL, 0, NULL, '',
                       strftime('%Y-%m-%d %H:%M:%S', 'now') || '+00:00'
                FROM "_NewTeams";
                """);
            // Every rogaine runner is on their name's team, or on none; a rogaine runner has no leg.
            migrationBuilder.Sql("""
                UPDATE "ParticipantDays" SET
                    "TeamId" = (SELECT t."Id" FROM "_RogaineLinks" l
                                JOIN "_NewTeams" t ON t."DayId" = l."DayId" AND t."GroupId" = l."GroupId" AND t."K" = l."K"
                                WHERE l."LinkId" = "ParticipantDays"."Id"),
                    "Leg" = NULL
                WHERE "Id" IN (SELECT "LinkId" FROM "_RogaineLinks");
                """);

            // A name no rogaine day used: kept in an additional field.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "_LegacyTeams" AS
                SELECT p."Id" AS "ParticipantId", trim(p."Team") AS "Value"
                FROM "Participants" p
                WHERE trim(p."Team") <> ''
                  AND NOT EXISTS (SELECT 1 FROM "_RogaineLinks" l WHERE l."ParticipantId" = p."Id" AND l."K" <> '');
                """);
            migrationBuilder.Sql($"""
                INSERT INTO "CustomFields" ("Key", "Label", "Kind", "OptionsJson", "Source", "Order")
                SELECT '{LegacyFieldKey}', '{LegacyFieldLabel}', 'Text', '', 'user',
                       COALESCE((SELECT MAX("Order") FROM "CustomFields"), -1) + 1
                WHERE EXISTS (SELECT 1 FROM "_LegacyTeams")
                  AND NOT EXISTS (SELECT 1 FROM "CustomFields" WHERE "Key" = '{LegacyFieldKey}');
                """);
            migrationBuilder.Sql($"""
                INSERT INTO "ParticipantFieldValues" ("ParticipantId", "Key", "Value")
                SELECT l."ParticipantId", '{LegacyFieldKey}', l."Value" FROM "_LegacyTeams" l
                WHERE NOT EXISTS (SELECT 1 FROM "ParticipantFieldValues" v
                                  WHERE v."ParticipantId" = l."ParticipantId" AND v."Key" = '{LegacyFieldKey}');
                """);

            migrationBuilder.Sql("""
                DROP TABLE "_LegacyTeams";
                DROP TABLE "_NewTeams";
                DROP TABLE "_RogaineLinks";
                """);

            migrationBuilder.DropColumn(
                name: "Team",
                table: "Participants");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Team",
                table: "Participants",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            // Best effort: the name of the participant's first team without legs, else the kept field value.
            migrationBuilder.Sql($"""
                UPDATE "Participants" SET "Team" = COALESCE(
                    (SELECT t."Name" FROM "ParticipantDays" pd
                     JOIN "Teams" t ON t."Id" = pd."TeamId"
                     JOIN "Days" d ON d."Id" = pd."EventDayId"
                     WHERE pd."ParticipantId" = "Participants"."Id" AND pd."Leg" IS NULL
                     ORDER BY d."Number" LIMIT 1),
                    (SELECT v."Value" FROM "ParticipantFieldValues" v
                     WHERE v."ParticipantId" = "Participants"."Id" AND v."Key" = '{LegacyFieldKey}'),
                    '');
                """);

            migrationBuilder.RenameIndex(
                name: "IX_ParticipantDays_TeamId_Leg",
                table: "ParticipantDays",
                newName: "IX_ParticipantDays_RelayTeamId_Leg");

            migrationBuilder.RenameColumn(
                name: "TeamId",
                table: "ParticipantDays",
                newName: "RelayTeamId");

            migrationBuilder.RenameIndex(
                name: "IX_Teams_EventDayId_Number",
                table: "Teams",
                newName: "IX_RelayTeams_EventDayId_Number");

            migrationBuilder.RenameTable(
                name: "Teams",
                newName: "RelayTeams");
        }

        // The matching key of a name as SQL — a frozen copy of TextKey.Of (2026-12-20): invisible characters dropped,
        // whitespace runs → one space, trimmed, upper case (SQLite's upper() folds only ASCII, so every Cyrillic letter is
        // listed), Cyrillic letters that look like Latin capitals → the Latin letter.
        internal static string Key(string column)
        {
            var expr = column;
            foreach (var ch in Invisible)
                expr = $"replace({expr}, char({(int)ch}), '')";
            foreach (var ch in Spaces)
                expr = $"replace({expr}, char({(int)ch}), ' ')";
            for (var i = 0; i < 6; i++)
                expr = $"replace({expr}, '  ', ' ')";
            expr = $"upper(trim({expr}))";
            foreach (var (from, to) in CyrillicMap())
                expr = $"replace({expr}, char({(int)from}), char({(int)to}))";
            return expr;
        }

        private static readonly int[] Invisible = [0x200B, 0x200C, 0x200D, 0x2060, 0xFEFF, 0x00AD];

        private static readonly int[] Spaces =
        [
            0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x85, 0xA0, 0x1680, 0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006,
            0x2007, 0x2008, 0x2009, 0x200A, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000
        ];

        private static readonly Dictionary<char, char> LookAlikes = new()
        {
            ['А'] = 'A', ['В'] = 'B', ['Е'] = 'E', ['К'] = 'K', ['М'] = 'M', ['Н'] = 'H', ['О'] = 'O', ['Р'] = 'P',
            ['С'] = 'C', ['Т'] = 'T', ['Х'] = 'X', ['У'] = 'Y', ['І'] = 'I', ['Ѕ'] = 'S', ['Ј'] = 'J'
        };

        // Every Cyrillic letter (U+0400…U+045F, Ґ/ґ) whose key differs from itself, mapped straight to its key letter.
        private static IEnumerable<(int From, int To)> CyrillicMap()
        {
            var letters = Enumerable.Range(0x0400, 0x60).Append(0x0490).Append(0x0491).Select(c => (char)c);
            foreach (var ch in letters)
            {
                var upper = char.ToUpperInvariant(ch);
                var key = LookAlikes.TryGetValue(upper, out var latin) ? latin : upper;
                if (key != ch)
                    yield return (ch, key);
            }
        }
    }
}
