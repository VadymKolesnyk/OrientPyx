using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.Event
{
    /// <inheritdoc />
    public partial class TeamRankings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TeamRankingGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    EventDayId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RankingId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetGroupId = table.Column<Guid>(type: "TEXT", nullable: true),
                    GroupId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ScoresPoints = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamRankingGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TeamRankings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    EventDayId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Order = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamRankings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TeamRankingGroups_EventDayId",
                table: "TeamRankingGroups",
                column: "EventDayId");

            migrationBuilder.CreateIndex(
                name: "IX_TeamRankings_EventDayId",
                table: "TeamRankings",
                column: "EventDayId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TeamRankingGroups");

            migrationBuilder.DropTable(
                name: "TeamRankings");
        }
    }
}
