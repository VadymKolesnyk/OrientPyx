using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.App
{
    /// <summary>
    /// The rank rules of Додаток 90 (спортивне орієнтування): the relay «МСУ» regions condition («не менше шести
    /// областей», default 6), and the «Таблиця оцінки спортивних результатів» points of «б/р» (0,3), «б/р ю» (0,1) and
    /// «III-ю» (0,1, counted as «без розряду (юнаки)») — moved only from the former seeded values (0,5 / 0,3 / 0,5), so a
    /// rank edited on «Розряди» keeps its points.
    /// </summary>
    public partial class RankRulesAppendix90 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RankMinRegionsRelay",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 6);

            migrationBuilder.Sql("UPDATE \"Ranks\" SET \"Points\" = 0.3 WHERE \"Name\" = 'б/р' AND \"Points\" = 0.5;");
            migrationBuilder.Sql("UPDATE \"Ranks\" SET \"Points\" = 0.1 WHERE \"Name\" = 'б/р ю' AND \"Points\" = 0.3;");
            migrationBuilder.Sql("UPDATE \"Ranks\" SET \"Points\" = 0.1 WHERE \"Name\" = 'III-ю' AND \"Points\" = 0.5;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"Ranks\" SET \"Points\" = 0.5 WHERE \"Name\" = 'III-ю' AND \"Points\" = 0.1;");
            migrationBuilder.Sql("UPDATE \"Ranks\" SET \"Points\" = 0.3 WHERE \"Name\" = 'б/р ю' AND \"Points\" = 0.1;");
            migrationBuilder.Sql("UPDATE \"Ranks\" SET \"Points\" = 0.5 WHERE \"Name\" = 'б/р' AND \"Points\" = 0.3;");

            migrationBuilder.DropColumn(
                name: "RankMinRegionsRelay",
                table: "Settings");
        }
    }
}
