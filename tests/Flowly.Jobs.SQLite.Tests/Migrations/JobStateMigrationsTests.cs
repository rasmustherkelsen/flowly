using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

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

        [Fact]
        public async Task RemovesCustomStatesAndAliveStatusesWithoutAJob()
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await using var context = CreateContext(connection);
            await context.GetService<IMigrator>().MigrateAsync("RecurringJobTriggered");
            var jobType = new JobType { Name = "MigratedJob" };
            context.JobTypes.Add(jobType);
            await context.SaveChangesAsync();
            var keptJobIdentifier = Guid.NewGuid();
            var orphanedJobIdentifier = Guid.NewGuid();
            // Inserted with SQL because the current Job entity has columns that later migrations add.
            await context.Database.ExecuteSqlAsync(
                $"""
                 INSERT INTO "Jobs" ("JobIdentifier", "JobTypeId", "JobTypeName", "Description", "Created", "CurrentState", "IsRecurringJob", "RetryAttempt")
                 VALUES ({keptJobIdentifier.ToString().ToUpperInvariant()}, {jobType.Id}, 'MigratedJob', 'desc', 0, 'Created', 0, 0)
                 """);
            foreach (var jobIdentifier in new[] { keptJobIdentifier, orphanedJobIdentifier })
            {
                context.CustomJobStates.Add(new CustomJobState { JobIdentifier = jobIdentifier, CustomState = "{}" });
                context.JobAliveStatuses.Add(new JobAliveStatus { JobIdentifier = jobIdentifier, LastAliveTimestamp = DateTimeOffset.UtcNow });
            }
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            await context.Database.MigrateAsync();

            Assert.Equal(keptJobIdentifier, (await context.CustomJobStates.SingleAsync()).JobIdentifier);
            Assert.Equal(keptJobIdentifier, (await context.JobAliveStatuses.SingleAsync()).JobIdentifier);
        }
    }

    private static JobStateDataContext CreateContext(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<JobStateDataContext>()
            .UseSqlite(connection, options => options.MigrationsAssembly("Flowly.Jobs.SQLite"))
            .Options);
}
