using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowly.Jobs.SqlServer.Migrations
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
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FirstTriggered",
                table: "Jobs",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxRunDurationSeconds",
                table: "Jobs",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StartGracePeriodSeconds",
                table: "Jobs",
                type: "int",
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
