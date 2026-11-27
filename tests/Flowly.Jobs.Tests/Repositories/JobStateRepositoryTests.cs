using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Tests.Helpers;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Tests.Repositories;

public class JobStateRepositoryTests
{
    public class FlowlysysCreateJobStateMessage
    {
        [Fact]
        public async Task StoresJobWithCorrectProperties()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = new JobId();
            var typeName = UniqueTypeName();
            var created = DateTime.UtcNow;

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, typeName, "My description", created));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Equal(jobId.InnerId, job.JobIdentifier);
            Assert.Equal("My description", job.Description);
            Assert.Equal(typeName, job.JobTypeName);
        }

        [Fact]
        public async Task SetsInitialStateToCreated()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = new JobId();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, UniqueTypeName(), "desc", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Equal(JobState.Created, job.CurrentState);
        }

        [Fact]
        public async Task CreatesJobTypeForNewTypeName()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var typeName = UniqueTypeName();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(new JobId(), typeName, "desc", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var jobType = await context.JobTypes.SingleOrDefaultAsync(t => t.Name == typeName);
            Assert.NotNull(jobType);
        }

        [Fact]
        public async Task WhenSameTypeName_ReusesSameJobTypeId()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var typeName = UniqueTypeName();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(new JobId(), typeName, "desc", DateTime.UtcNow));
            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(new JobId(), typeName, "desc", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var count = await context.JobTypes.CountAsync(t => t.Name == typeName);
            Assert.Equal(1, count);
        }
    }

    public class FlowlysysCreateRecurringJobStateMessage
    {
        [Fact]
        public async Task WhenJobTypeDoesNotExist_CreatesNewRecurringJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = new JobId();
            var typeName = UniqueTypeName();

            await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "Recurring desc", DateTime.UtcNow, "0 2 * * *"),
                jobId);

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.True(job.IsRecurringJob);
            Assert.Equal("0 2 * * *", job.CronExpression);
            Assert.Equal(typeName, job.JobTypeName);
        }

        [Fact]
        public async Task WhenJobTypeAlreadyExists_ResetsStateAndUpdatesCron()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var typeName = UniqueTypeName();

            var originalJobId = new JobId();
            await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", DateTime.UtcNow, "0 1 * * *"),
                originalJobId);

            await SetJobStarted(factory, originalJobId);

            await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", DateTime.UtcNow, "0 3 * * *"),
                new JobId());

            await using var context = await factory.CreateDbContextAsync();
            var jobs = await context.Jobs.Where(j => j.JobTypeName == typeName).ToListAsync();
            var job = Assert.Single(jobs);
            Assert.Equal("0 3 * * *", job.CronExpression);
            Assert.Equal(JobState.Created, job.CurrentState);
            Assert.Null(job.Started);
            Assert.Null(job.Completed);
        }
    }

    public class FlowlysysUpdateJobStateMessage
    {
        [Fact]
        public async Task WithStarted_SetsStartedTimestampAndRetryAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);

            await repository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow, RetryAttempt: 2));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Equal(2, job.RetryAttempt);
            Assert.NotNull(job.Started);
        }

        [Fact]
        public async Task WithStarted_ClearsCompletedTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, completed: DateTimeOffset.UtcNow);

            await repository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Null(job.Completed);
        }

        [Theory]
        [InlineData(JobState.Failed)]
        [InlineData(JobState.Completed)]
        [InlineData(JobState.Started)]
        public async Task WithStarted_WithRealFaultReason_StartsJobAndKeepsFaultReason(JobState previousState)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: previousState, started: DateTimeOffset.UtcNow.AddHours(-1), completed: DateTimeOffset.UtcNow, faultReason: "previous error");

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow.AddMinutes(1), RetryAttempt: 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Equal("previous error", job.FaultReason);
            Assert.Null(job.Completed);
            Assert.Equal(1, job.RetryAttempt);
        }

        [Fact]
        public async Task WithStarted_AfterJobWasMarkedAsHung_StartsJobAndClearsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-1));
            await jobStateRepository.FailHungJobs(TimeSpan.FromMinutes(30));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Null(job.Completed);
        }

        [Fact]
        public async Task WithStarted_StampedBeforeJobWasMarkedAsHung_ClearsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-1));
            await jobStateRepository.FailHungJobs(TimeSpan.FromMinutes(30));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow.AddMinutes(-40)));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
        }

        [Theory]
        [InlineData(JobState.Failed, -60)]
        [InlineData(JobState.Failed, 0)]
        [InlineData(JobState.Failed, 60)]
        [InlineData(JobState.Started, -60)]
        [InlineData(JobState.Started, 60)]
        public async Task WithStarted_WithHungJobFaultReason_ClearsFaultReasonWhateverTheTimestamps(JobState previousState, int startedOffsetSeconds)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var markedAsHung = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var jobId = await SeedJob(
                factory,
                state: previousState,
                started: markedAsHung.AddHours(-1),
                completed: previousState == JobState.Failed ? markedAsHung : null,
                faultReason: JobStateRepository.HungJobFaultReason);

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, markedAsHung.AddSeconds(startedOffsetSeconds)));

            Assert.Null((await GetJob(factory, jobId)).FaultReason);
        }

        [Fact]
        public async Task WithStarted_OfAttemptThatStartedBeforeTheJobFailed_StartsJobAndKeepsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "real reason", started.AddSeconds(1)));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Equal("real reason", job.FaultReason);
        }

        [Fact]
        public async Task WithStarted_SecondLateStartAfterRealFailure_KeepsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "real reason", started.AddSeconds(10)));
            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started.AddSeconds(5), RetryAttempt: 1));

            Assert.Equal("real reason", (await GetJob(factory, jobId)).FaultReason);
        }

        [Fact]
        public async Task WithStarted_DuplicateLateStartAfterRealFailure_KeepsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "real reason", started.AddSeconds(1)));
            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started));

            Assert.Equal("real reason", (await GetJob(factory, jobId)).FaultReason);
        }

        [Fact]
        public async Task WithStarted_OfRecurringJobThatFailed_StartsJobAndKeepsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(
                factory,
                state: JobState.Failed,
                isRecurring: true,
                started: DateTimeOffset.UtcNow.AddHours(-1),
                completed: DateTimeOffset.UtcNow.AddMinutes(-30),
                faultReason: "previous error");

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Equal("previous error", job.FaultReason);
        }

        [Fact]
        public async Task WithStarted_ReplacesStartedTimestampOfPreviousAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-1));
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started));

            Assert.Equal(started, (await GetJob(factory, jobId)).Started);
        }

        [Fact]
        public async Task WithCompleted_KeepsStartedTimestampAndRetryAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started, RetryAttempt: 2));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, started.AddMinutes(1)));

            var job = await GetJob(factory, jobId);
            Assert.Equal(started, job.Started);
            Assert.Equal(2, job.RetryAttempt);
        }

        [Fact]
        public async Task WithCompleted_SetsCompletedTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);

            await repository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.NotNull(job.Completed);
        }

        [Fact]
        public async Task WithCompleted_ClearsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, faultReason: "previous error");

            await repository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Null(job.FaultReason);
        }

        [Fact]
        public async Task WithUnsupportedState_Throws()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                repository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Failed, DateTime.UtcNow)));
        }
    }

    public class UpdateJobFailed
    {
        [Fact]
        public async Task SetsStateToFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);

            await repository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "something broke", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Equal(JobState.Failed, job.CurrentState);
        }

        [Fact]
        public async Task StoresFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);

            await repository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "something broke", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.Equal("something broke", job.FaultReason);
        }

        [Fact]
        public async Task SetsCompletedTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);

            await repository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "err", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.NotNull(job.Completed);
        }

        [Fact]
        public async Task KeepsStartedTimestampAndRetryAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started, RetryAttempt: 2));

            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "err", started.AddMinutes(1)));

            var job = await GetJob(factory, jobId);
            Assert.Equal(started, job.Started);
            Assert.Equal(2, job.RetryAttempt);
        }
    }

    public class RemoveCompletedJobsOlderThan
    {
        [Fact]
        public async Task RemovesCompletedJobOlderThanThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsCompletedJobWithinThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddMinutes(-5));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsRecurringCompletedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2), isRecurring: true);

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsFailedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }
    }

    public class RemoveFailedJobsOlderThan
    {
        [Fact]
        public async Task RemovesFailedJobOlderThanThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsFailedJobWithinThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddMinutes(-5));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsRecurringFailedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2), isRecurring: true);

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsCompletedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }
    }

    public class Query
    {
        [Fact]
        public async Task WithNoFilter_ReturnsAllNonRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            await SeedJob(factory);
            await SeedJob(factory);
            await SeedJob(factory, isRecurring: true);

            var results = await repository.Query(new JobQuery());

            Assert.Equal(2, results.Count);
        }

        [Fact]
        public async Task FilterByJobId_ReturnsOnlyMatchingJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var targetJobId = await SeedJob(factory);
            await SeedJob(factory);

            var results = await repository.Query(JobQuery.ById(targetJobId.InnerId));

            var result = Assert.Single(results);
            Assert.Equal(targetJobId.InnerId, result.JobIdentifier);
        }

        [Fact]
        public async Task FilterByJobType_ReturnsOnlyMatchingTypeJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var typeName = UniqueTypeName();
            await SeedJob(factory, typeName: typeName);
            await SeedJob(factory, typeName: typeName);
            await SeedJob(factory);

            var results = await repository.Query(JobQuery.ByJobType(typeName));

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.Equal(typeName, r.JobTypeName));
        }

        [Fact]
        public async Task ExcludesRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            await SeedJob(factory, isRecurring: true);

            var results = await repository.Query(new JobQuery());

            Assert.Empty(results);
        }
    }

    public class GetRecurringJobs
    {
        [Fact]
        public async Task ReturnsOnlyRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            await SeedJob(factory, isRecurring: true);
            await SeedJob(factory);

            var results = await repository.GetRecurringJobs();

            Assert.Single(results);
        }

        [Fact]
        public async Task MapsAllPropertiesCorrectly()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory);
            var typeName = UniqueTypeName();
            var jobId = new JobId();
            await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "Recurring desc", DateTime.UtcNow, "0 6 * * *"),
                jobId);

            var results = await repository.GetRecurringJobs();

            var job = Assert.Single(results);
            Assert.Equal(jobId.InnerId, job.JobId);
            Assert.Equal(typeName, job.JobTypeName);
            Assert.Equal("Recurring desc", job.Description);
            Assert.Equal("0 6 * * *", job.CronExpression);
        }
    }

    public class FailHungJobs
    {
        private static readonly TimeSpan Threshold = TimeSpan.FromMinutes(30);

        [Fact]
        public async Task FailsStartedJobWithStaleAliveSignal()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddMinutes(-31));

            await jobStateRepository.FailHungJobs(Threshold);

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("Hung job", job.FaultReason);
            Assert.NotNull(job.Completed);
        }

        [Fact]
        public async Task KeepsLongRunningJobWithCurrentAliveSignal()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddDays(-7));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddSeconds(-30));

            await jobStateRepository.FailHungJobs(Threshold);

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Null(job.Completed);
        }

        [Fact]
        public async Task KeepsJobThatStartedRecentlyWithStaleAliveSignal()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddMinutes(-5));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddDays(-1));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsJobWaitingForDelayedRetryWithAliveTimestampInTheFuture()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddHours(4));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task FailsJobStartedBeforeThresholdWithoutAliveStatus()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddMinutes(-31));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsRecentlyStartedJobWithoutAliveStatus()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddMinutes(-29));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task IgnoresAliveSignalOfOtherJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var hungJobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            var aliveJobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await SeedAliveStatus(factory, hungJobId, DateTimeOffset.UtcNow.AddHours(-1));
            await SeedAliveStatus(factory, aliveJobId, DateTimeOffset.UtcNow);

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Failed, (await GetJob(factory, hungJobId)).CurrentState);
            Assert.Equal(JobState.Started, (await GetJob(factory, aliveJobId)).CurrentState);
        }

        [Theory]
        [InlineData(JobState.Created)]
        [InlineData(JobState.Completed)]
        [InlineData(JobState.Failed)]
        public async Task KeepsJobThatIsNotStarted(JobState state)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var completed = DateTimeOffset.UtcNow.AddHours(-1);
            var jobId = await SeedJob(factory, state: state, started: DateTimeOffset.UtcNow.AddDays(-2), completed: completed, faultReason: "original reason");
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddDays(-2));

            await jobStateRepository.FailHungJobs(Threshold);

            var job = await GetJob(factory, jobId);
            Assert.Equal(state, job.CurrentState);
            Assert.Equal("original reason", job.FaultReason);
        }

        [Fact]
        public async Task KeepsCreatedJobThatNeverStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory);
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddDays(-2));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Created, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddDays(-2), isRecurring: true);

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Theory]
        [InlineData(JobState.Started)]
        [InlineData(JobState.Completed)]
        public async Task LeavesFailedJobCorrectableByLateStateUpdate(JobState lateState)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory);
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await jobStateRepository.FailHungJobs(Threshold);

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, lateState, DateTime.UtcNow));
            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(lateState, (await GetJob(factory, jobId)).CurrentState);
        }
    }

    private static string UniqueTypeName() => $"JobType_{Guid.NewGuid():N}";

    private static async Task<JobId> SeedJob(
        SqliteDbContextFactory factory,
        string? typeName = null,
        JobState state = JobState.Created,
        bool isRecurring = false,
        DateTimeOffset? started = null,
        DateTimeOffset? completed = null,
        string? faultReason = null)
    {
        var jobId = new JobId();
        var resolvedTypeName = typeName ?? UniqueTypeName();

        await using var context = await factory.CreateDbContextAsync();

        var jobType = await context.JobTypes.FirstOrDefaultAsync(t => t.Name == resolvedTypeName);
        if (jobType == null)
        {
            jobType = new JobType { Name = resolvedTypeName };
            context.JobTypes.Add(jobType);
            await context.SaveChangesAsync();
        }

        var job = new Job
        {
            JobIdentifier = jobId.InnerId,
            JobTypeId = jobType.Id,
            JobTypeName = resolvedTypeName,
            Description = "Seeded job",
            Created = DateTimeOffset.UtcNow,
            CurrentState = state,
            IsRecurringJob = isRecurring,
            Started = started,
            Completed = completed,
            FaultReason = faultReason
        };

        context.Jobs.Add(job);
        await context.SaveChangesAsync();

        return jobId;
    }

    private static async Task SeedAliveStatus(SqliteDbContextFactory factory, JobId jobId, DateTimeOffset lastAlive)
    {
        await using var context = await factory.CreateDbContextAsync();
        context.JobAliveStatuses.Add(new JobAliveStatus { JobIdentifier = jobId.InnerId, LastAliveTimestamp = lastAlive });
        await context.SaveChangesAsync();
    }

    private static async Task<Job> GetJob(SqliteDbContextFactory factory, JobId jobId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Jobs.AsNoTracking().SingleAsync(j => j.JobIdentifier == jobId.InnerId);
    }

    private static async Task SetJobStarted(SqliteDbContextFactory factory, JobId jobId)
    {
        await using var context = await factory.CreateDbContextAsync();
        await context.Jobs
            .Where(j => j.JobIdentifier == jobId.InnerId)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.Started, DateTimeOffset.UtcNow)
                .SetProperty(p => p.CurrentState, JobState.Started));
    }
}
