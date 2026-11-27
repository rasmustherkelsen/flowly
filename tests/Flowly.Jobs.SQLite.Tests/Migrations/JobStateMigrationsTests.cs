using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.SQLite.Tests.Migrations;

public class JobStateMigrationsTests
{
    public class Migrate
    {
        [Fact]
        public async Task AppliesEveryMigrationAndLeavesTheModelWithoutPendingChanges()
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await using var context = CreateContext(connection);

            await context.Database.MigrateAsync();

            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
            Assert.False(context.Database.HasPendingModelChanges());
        }

        [Fact]
        public async Task StoresAndReadsTheTriggerOfARecurringJob()
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await using var context = CreateContext(connection);
            await context.Database.MigrateAsync();
            var triggered = new DateTimeOffset(2026, 11, 27, 8, 0, 0, TimeSpan.Zero);
            var jobType = new JobType { Name = "MigratedJob" };
            context.JobTypes.Add(jobType);
            await context.SaveChangesAsync();
            context.Jobs.Add(new Job
            {
                JobIdentifier = Guid.NewGuid(),
                JobTypeId = jobType.Id,
                JobTypeName = "MigratedJob",
                Description = "desc",
                Created = triggered,
                IsRecurringJob = true,
                Triggered = triggered
            });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            var job = await context.Jobs.SingleAsync();

            Assert.Equal(triggered, job.Triggered);
        }
    }

    private static JobStateDataContext CreateContext(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<JobStateDataContext>()
            .UseSqlite(connection, options => options.MigrationsAssembly("Flowly.Jobs.SQLite"))
            .Options);
}
