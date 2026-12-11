using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowly.Jobs.SQLite.Migrations
{
    /// <inheritdoc />
    public partial class RecurringJobFailureDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Enabled",
                table: "Jobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<long>(
                name: "FirstTriggered",
                table: "Jobs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxRunDurationSeconds",
                table: "Jobs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StartGracePeriodSeconds",
                table: "Jobs",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Enabled",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "FirstTriggered",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "MaxRunDurationSeconds",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "StartGracePeriodSeconds",
                table: "Jobs");
        }
    }
}
