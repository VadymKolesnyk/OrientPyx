using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.Event
{
    /// <inheritdoc />
    public partial class GroupPunchInterval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PunchIntervalSeconds",
                table: "GroupDaySettings",
                type: "INTEGER",
                nullable: true);

            // A competition made before the check keeps the results it has: 0 = not checked, for every group that already
            // runs a rogaine (or a plugin format, whose id has a dot — it may be based on one). A new group gets the
            // discipline's 1 min.
            migrationBuilder.Sql("""
                UPDATE "GroupDaySettings"
                SET "PunchIntervalSeconds" = 0
                WHERE COALESCE("DisciplineOverride",
                               (SELECT d."DefaultDiscipline" FROM "Days" d WHERE d."Id" = "GroupDaySettings"."EventDayId")) = 'Rogaine'
                   OR COALESCE("DisciplineOverride",
                               (SELECT d."DefaultDiscipline" FROM "Days" d WHERE d."Id" = "GroupDaySettings"."EventDayId")) LIKE '%.%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PunchIntervalSeconds",
                table: "GroupDaySettings");
        }
    }
}
