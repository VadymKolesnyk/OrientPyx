using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.Event
{
    /// <inheritdoc />
    public partial class ParticipantSportsSociety : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SportsSociety",
                table: "Participants",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            // «ФСТ» becomes a participant column. Its values move from the additional field that held it: the field keyed
            // «fst» (what a user field named «ФСТ» got), then a field named «ФСТ» / «FST» (any of these cases, no spaces).
            // The first non-blank value wins; both fields go. Correlated subqueries only; SQLite's lower() folds only
            // ASCII, so the Cyrillic spellings are listed.
            const string userField = "replace(f.Label, ' ', '') IN ('ФСТ', 'фст', 'Фст', 'FST', 'fst', 'Fst')";
            migrationBuilder.Sql($"""
                UPDATE Participants SET SportsSociety = COALESCE(
                    (SELECT trim(v.Value) FROM ParticipantFieldValues v LEFT JOIN CustomFields f ON f.Key = v.Key
                     WHERE v.ParticipantId = Participants.Id AND (v.Key = 'fst' OR {userField}) AND trim(v.Value) <> ''
                     ORDER BY CASE WHEN v.Key = 'fst' THEN 0 ELSE 1 END, f."Order", v.Key LIMIT 1), '');
                """);
            migrationBuilder.Sql($"""
                DELETE FROM ParticipantFieldValues WHERE Key = 'fst'
                    OR Key IN (SELECT f.Key FROM CustomFields f WHERE {userField});
                """);
            migrationBuilder.Sql($"""
                DELETE FROM CustomFields WHERE Key = 'fst' OR Key IN (SELECT f.Key FROM CustomFields f WHERE {userField});
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SportsSociety",
                table: "Participants");
        }
    }
}
