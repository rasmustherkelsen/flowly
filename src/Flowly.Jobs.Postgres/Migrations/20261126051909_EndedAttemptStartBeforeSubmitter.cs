using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowly.Jobs.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class EndedAttemptStartBeforeSubmitter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "Jobs",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EndedAttempt",
                table: "Jobs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartBefore",
                table: "Jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedBy",
                table: "Jobs",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_CorrelationId",
                table: "Jobs",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_SubmittedBy_Created",
                table: "Jobs",
                columns: new[] { "SubmittedBy", "Created" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Jobs_CorrelationId",
                table: "Jobs");

            migrationBuilder.DropIndex(
                name: "IX_Jobs_SubmittedBy_Created",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "EndedAttempt",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "StartBefore",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "SubmittedBy",
                table: "Jobs");
        }
    }
}
