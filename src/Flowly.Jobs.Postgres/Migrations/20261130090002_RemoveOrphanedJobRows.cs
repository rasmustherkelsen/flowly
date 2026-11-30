using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowly.Jobs.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class RemoveOrphanedJobRows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DELETE FROM ""CustomJobStates"" WHERE NOT EXISTS (SELECT 1 FROM ""Jobs"" WHERE ""Jobs"".""JobIdentifier"" = ""CustomJobStates"".""JobIdentifier"");");

            migrationBuilder.Sql(@"DELETE FROM ""JobAliveStatuses"" WHERE NOT EXISTS (SELECT 1 FROM ""Jobs"" WHERE ""Jobs"".""JobIdentifier"" = ""JobAliveStatuses"".""JobIdentifier"");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
