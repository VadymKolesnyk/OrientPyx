using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrientPyx.DataAccess.Persistence.Migrations.Event
{
    /// <inheritdoc />
    public partial class GroupMinAgeSum : Migration
    {
        // A group named «letters + a number ≥ 100» («Ж135», «МІКС 165») is a veterans' relay: the number is the least sum
        // of the runners' ages (Models/GroupName.AgeSum), never an age. The letters are the ones GroupName.Parse reads as
        // a sex (a single letter right before the number; «МІКС» / «MIX», maybe with a space), the Cyrillic look-alikes
        // folded to Latin. This copy must not change after it shipped.
        private const string Digits = "substr(trim(\"Name\"), length(rtrim(trim(\"Name\"), '0123456789')) + 1)";
        private const string Letters =
            "upper(replace(replace(replace(replace(replace(replace(replace(replace(" +
            "rtrim(trim(\"Name\"), '0123456789'), 'М', 'M'), 'м', 'M'), 'І', 'I'), 'і', 'I'), 'К', 'K'), 'к', 'K'), 'С', 'C'), 'с', 'C'))";

        /// <summary>
        /// The existing groups: «Мін. сума віку» from the name, and the age window the former code derived from the same
        /// number («135 years old» — every runner red as too young) cleared where it is still that derived window (the
        /// competition's year, or the group's own creation year for a competition without a date, minus the number).
        /// </summary>
        internal const string FillFromNamesSql =
            "UPDATE \"Groups\" SET \"MinAgeSum\" = CAST(" + Digits + " AS INTEGER) " +
            "WHERE length(" + Digits + ") BETWEEN 3 AND 6 AND CAST(" + Digits + " AS INTEGER) >= 100 " +
            "AND (" + Letters + " IN ('Ж', 'ж', 'Ч', 'ч', 'M', 'W') OR trim(" + Letters + ") IN ('MIKC', 'MIX'));\n" +
            "UPDATE \"Groups\" SET \"MaxBirthYear\" = NULL " +
            "WHERE \"MinAgeSum\" IS NOT NULL AND \"MinBirthYear\" IS NULL AND \"MaxBirthYear\" IS NOT NULL " +
            "AND \"MaxBirthYear\" + \"MinAgeSum\" IN (" +
            "(SELECT CAST(substr(\"StartDate\", 1, 4) AS INTEGER) FROM \"Competition\" WHERE \"StartDate\" IS NOT NULL LIMIT 1), " +
            "CAST(substr(\"CreatedAt\", 1, 4) AS INTEGER));";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MinAgeSum",
                table: "Groups",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.Sql(FillFromNamesSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MinAgeSum",
                table: "Groups");
        }
    }
}
