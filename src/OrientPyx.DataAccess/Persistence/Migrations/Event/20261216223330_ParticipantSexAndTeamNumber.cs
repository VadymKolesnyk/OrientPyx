using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.Event
{
    /// <inheritdoc />
    public partial class ParticipantSexAndTeamNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ScoringTeamNumber",
                table: "Participants",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Sex",
                table: "Participants",
                type: "TEXT",
                nullable: true);

            // «Стать» becomes a participant column. Its values move from the additional fields that held it, by priority:
            // the plugins' field «gender» (Зважена естафета, Пліч-о-пліч), then a user field named «Стать» (any case, no
            // spaces). The first value that reads as a sex wins; an unrecognised value is dropped. Both fields go.
            // Correlated subqueries only (no UPDATE … FROM). SQLite's lower() folds only ASCII, so every Cyrillic
            // spelling is listed in its case variants.
            var sex = $"CASE WHEN {Cleaned("v.Value")} IN ({Spellings(MaleWords)}) THEN 'Male' "
                + $"WHEN {Cleaned("v.Value")} IN ({Spellings(FemaleWords)}) THEN 'Female' END";
            var userField = $"replace(f.Label, ' ', '') IN ({Spellings(["стать"])})";
            migrationBuilder.Sql($"""
                UPDATE Participants SET Sex = COALESCE(
                    (SELECT {sex} FROM ParticipantFieldValues v
                     WHERE v.ParticipantId = Participants.Id AND v.Key = 'gender'),
                    (SELECT {sex} FROM ParticipantFieldValues v JOIN CustomFields f ON f.Key = v.Key
                     WHERE v.ParticipantId = Participants.Id AND f.Key <> 'gender' AND {userField} AND ({sex}) IS NOT NULL
                     ORDER BY f."Order", f.Key LIMIT 1));
                """);
            migrationBuilder.Sql($"""
                DELETE FROM ParticipantFieldValues WHERE Key = 'gender'
                    OR Key IN (SELECT f.Key FROM CustomFields f WHERE {userField});
                """);
            migrationBuilder.Sql($"""
                DELETE FROM CustomFields WHERE Key = 'gender' OR Key IN (SELECT f.Key FROM CustomFields f WHERE {userField});
                """);
        }

        // The spellings of a sex at the time of this migration (a copy, never to change: SexRules may grow).
        private static readonly string[] MaleWords = ["ч", "чол", "чоловіча", "чоловік", "м", "m", "male", "1"];
        private static readonly string[] FemaleWords = ["ж", "жін", "жіноча", "жінка", "f", "female", "w", "0"];

        // The value trimmed, a trailing dot dropped, ASCII letters lower-cased.
        private static string Cleaned(string column) => $"lower(trim(rtrim(trim({column}), '.')))";

        // Every word in lower, UPPER and Capitalised case, as an SQL list.
        private static string Spellings(IEnumerable<string> words) =>
            string.Join(", ", words
                .SelectMany(w => new[] { w, w.ToUpperInvariant(), char.ToUpperInvariant(w[0]) + w[1..] })
                .Distinct(StringComparer.Ordinal)
                .Select(w => "'" + w.Replace("'", "''", StringComparison.Ordinal) + "'"));

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ScoringTeamNumber",
                table: "Participants");

            migrationBuilder.DropColumn(
                name: "Sex",
                table: "Participants");
        }
    }
}
