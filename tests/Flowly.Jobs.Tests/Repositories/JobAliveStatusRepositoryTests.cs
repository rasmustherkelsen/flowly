using System.Data.Common;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Flowly.Jobs.Tests.Repositories;

public class JobAliveStatusRepositoryTests
{
    public class CreateJobAliveStatus
    {
        [Fact]
        public async Task StoresJobIdentifierAndTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            var timestamp = DateTimeOffset.UtcNow;

            await repository.CreateJobAliveStatus(jobId, timestamp);

            await using var context = await factory.CreateDbContextAsync();
            var status = await context.JobAliveStatuses.SingleOrDefaultAsync(s => s.JobIdentifier == jobId.InnerId);
            Assert.NotNull(status);
            Assert.Equal(jobId.InnerId, status.JobIdentifier);
        }

        [Fact]
        public async Task WhenAliveSignalWasStoredFirst_KeepsLaterTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            await repository.SetJobAliveStatus(jobId, BaseTime.AddHours(2));

            await repository.CreateJobAliveStatus(jobId, BaseTime);

            Assert.Equal(BaseTime.AddHours(2), await GetLastAlive(factory, jobId));
        }

        [Fact]
        public async Task WhenEarlierAliveSignalWasStoredFirst_MovesTimestampForward()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            await repository.SetJobAliveStatus(jobId, BaseTime);

            await repository.CreateJobAliveStatus(jobId, BaseTime.AddMinutes(1));

            Assert.Equal(BaseTime.AddMinutes(1), await GetLastAlive(factory, jobId));
        }
    }

    public class SetJobAliveStatus
    {
        [Fact]
        public async Task UpdatesTimestampForExistingRecord()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            var initial = DateTimeOffset.UtcNow.AddMinutes(-5);
            await repository.CreateJobAliveStatus(jobId, initial);

            var updated = DateTimeOffset.UtcNow;
            await repository.SetJobAliveStatus(jobId, updated);

            await using var context = await factory.CreateDbContextAsync();
            var status = await context.JobAliveStatuses.SingleAsync(s => s.JobIdentifier == jobId.InnerId);
            Assert.True(status.LastAliveTimestamp >= updated.AddSeconds(-1));
        }

        [Fact]
        public async Task WithEarlierTimestamp_DoesNotMoveBackwards()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            await repository.CreateJobAliveStatus(jobId, BaseTime);
            await repository.SetJobAliveStatus(jobId, BaseTime.AddHours(2));

            await repository.SetJobAliveStatus(jobId, BaseTime.AddSeconds(30));

            Assert.Equal(BaseTime.AddHours(2), await GetLastAlive(factory, jobId));
        }

        [Fact]
        public async Task WithoutExistingRecord_StoresTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();

            await repository.SetJobAliveStatus(jobId, BaseTime);

            Assert.Equal(BaseTime, await GetLastAlive(factory, jobId));
        }

        [Theory]
        [InlineData("EXISTS")]
        [InlineData("INSERT")]
        public async Task WhenEarlierStatusIsCreatedConcurrently_KeepsLaterTimestamp(string commandFragment)
        {
            var runBeforeCommandInterceptor = new RunBeforeCommandInterceptor(commandFragment);
            using var factory = new SqliteDbContextFactory(runBeforeCommandInterceptor);
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            runBeforeCommandInterceptor.Action = () => repository.CreateJobAliveStatus(jobId, BaseTime);

            await repository.SetJobAliveStatus(jobId, BaseTime.AddHours(2));

            Assert.Null(runBeforeCommandInterceptor.Action);
            Assert.Equal(BaseTime.AddHours(2), await GetLastAlive(factory, jobId));
        }

        [Fact]
        public async Task LeavesOtherJobsUntouched()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory);
            var jobId = new JobId();
            var otherJobId = new JobId();
            await repository.CreateJobAliveStatus(jobId, BaseTime);
            await repository.CreateJobAliveStatus(otherJobId, BaseTime);

            await repository.SetJobAliveStatus(jobId, BaseTime.AddMinutes(1));

            Assert.Equal(BaseTime, await GetLastAlive(factory, otherJobId));
        }
    }

    private static readonly DateTimeOffset BaseTime = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task<DateTimeOffset> GetLastAlive(SqliteDbContextFactory factory, JobId jobId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.JobAliveStatuses
            .AsNoTracking()
            .Where(s => s.JobIdentifier == jobId.InnerId)
            .Select(s => s.LastAliveTimestamp)
            .SingleAsync();
    }

    private sealed class RunBeforeCommandInterceptor(string commandFragment) : DbCommandInterceptor
    {
        public Func<Task>? Action { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Action is { } action && command.CommandText.Contains(commandFragment))
            {
                Action = null;
                await action();
            }

            return result;
        }
    }
}
