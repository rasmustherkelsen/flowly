using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowly.Jobs.SQLite.Migrations
{
    /// <inheritdoc />
    public partial class RecurringJobTriggered : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Triggered",
                table: "Jobs",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Triggered",
                table: "Jobs");
        }
    }
}
