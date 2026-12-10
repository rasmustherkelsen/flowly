using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Tests.Fakes;
using Flowly.Jobs.Tests.Helpers;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Tests.Repositories;

public class JobAliveStatusRepositoryTests
{
    public class CreateJobAliveStatus
    {
        [Fact]
        public async Task StoresJobIdentifierAndTimestamp()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await repository.SetJobAliveStatus(jobId, BaseTime.AddHours(2));

            await repository.CreateJobAliveStatus(jobId, BaseTime);

            Assert.Equal(BaseTime.AddHours(2), await GetLastAlive(factory, jobId));
        }

        [Fact]
        public async Task WhenEarlierAliveSignalWasStoredFirst_MovesTimestampForward()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            var otherJobId = new JobId();
            await repository.CreateJobAliveStatus(jobId, BaseTime);
            await repository.CreateJobAliveStatus(otherJobId, BaseTime);

            await repository.SetJobAliveStatus(jobId, BaseTime.AddMinutes(1));

            Assert.Equal(BaseTime, await GetLastAlive(factory, otherJobId));
        }
    }

    public class SetJobAliveStatusOfHungJob
    {
        [Fact]
        public async Task WithLaterTimestamp_ReturnsJobToStartedAndClearsFailure()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Null(job.FaultReason);
            Assert.Equal(BaseTime, job.Started);
        }

        [Fact]
        public async Task WhenTheJobReturnsToStarted_RaisesOneRecoveryEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobAliveStatusRepository = new JobAliveStatusRepository(factory, jobFailureEvents);
            var jobId = await SeedHungJob(factory);

            await jobAliveStatusRepository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));
            await jobAliveStatusRepository.SetJobAliveStatus(jobId, HungAt.AddMinutes(2));

            var recovered = Assert.Single(jobFailureEvents.Recoveries);
            Assert.Equal(jobId.InnerId, recovered.JobIdentifier);
            Assert.Equal((await GetJob(factory, jobId)).JobTypeName, recovered.JobTypeName);
            Assert.False(recovered.Recurring);
        }

        [Fact]
        public async Task WhenTheJobStaysFailed_RaisesNoRecoveryEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobAliveStatusRepository = new JobAliveStatusRepository(factory, jobFailureEvents);
            var jobId = await SeedHungJob(factory);

            await jobAliveStatusRepository.SetJobAliveStatus(jobId, HungAt.AddMinutes(-1));

            Assert.Empty(jobFailureEvents.Recoveries);
        }

        [Fact]
        public async Task WithoutExistingAliveRecord_ReturnsJobToStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WithFutureTimestamp_ReturnsJobToStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);

            await repository.SetJobAliveStatus(jobId, HungAt.AddHours(3));

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WithTimestampBeforeItWasMarkedHung_KeepsJobFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(-1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal(JobStateRepository.HungJobFaultReason, job.FaultReason);
            Assert.Equal(HungAt, job.Completed);
        }

        [Fact]
        public async Task WithTimestampEqualToWhenItWasMarkedHung_KeepsJobFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);

            await repository.SetJobAliveStatus(jobId, HungAt);

            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenHandlerReportedFailure_KeepsJobFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory, retryAttempt: 1, endedAttempt: 1);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenHungAfterEarlierAttemptEnded_ReturnsJobToStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory, retryAttempt: 2, endedAttempt: 1);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenFailureWithOtherReason_KeepsJobFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, JobState.Failed, "Exception message", HungAt);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("Exception message", job.FaultReason);
        }

        [Fact]
        public async Task WhenJobCompleted_KeepsJobCompleted()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, JobState.Completed, null, HungAt, endedAttempt: 0);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            Assert.Equal(JobState.Completed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenJobIsRecurring_KeepsJobFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, JobState.Failed, JobStateRepository.HungJobFaultReason, HungAt, isRecurring: true);

            await repository.SetJobAliveStatus(jobId, HungAt.AddMinutes(1));

            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenTimestampDoesNotMoveForward_DoesNotUpdateJob()
        {
            var runBeforeCommandInterceptor = new RunBeforeCommandInterceptor("UPDATE \"Jobs\"");
            using var factory = new SqliteDbContextFactory(runBeforeCommandInterceptor);
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);
            await repository.SetJobAliveStatus(jobId, HungAt.AddHours(1));
            await SetFailed(factory, jobId);
            runBeforeCommandInterceptor.Action = () => Task.CompletedTask;

            await repository.SetJobAliveStatus(jobId, HungAt.AddHours(1));

            Assert.NotNull(runBeforeCommandInterceptor.Action);
            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenTimestampMovesForward_UpdatesJobOnce()
        {
            var runBeforeCommandInterceptor = new RunBeforeCommandInterceptor("UPDATE \"Jobs\"");
            using var factory = new SqliteDbContextFactory(runBeforeCommandInterceptor);
            var repository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedHungJob(factory);
            runBeforeCommandInterceptor.Action = () => Task.CompletedTask;

            await repository.SetJobAliveStatus(jobId, HungAt.AddHours(1));

            Assert.Null(runBeforeCommandInterceptor.Action);
        }

        private static async Task SetFailed(SqliteDbContextFactory factory, JobId jobId)
        {
            await using var context = await factory.CreateDbContextAsync();
            await context.Jobs
                .Where(j => j.JobIdentifier == jobId.InnerId)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(p => p.CurrentState, JobState.Failed)
                    .SetProperty(p => p.Completed, HungAt)
                    .SetProperty(p => p.FaultReason, JobStateRepository.HungJobFaultReason));
        }

        private static Task<JobId> SeedHungJob(SqliteDbContextFactory factory, int retryAttempt = 0, int? endedAttempt = null)
            => SeedJob(factory, JobState.Failed, JobStateRepository.HungJobFaultReason, HungAt, retryAttempt: retryAttempt, endedAttempt: endedAttempt);

        private static async Task<JobId> SeedJob(
            SqliteDbContextFactory factory,
            JobState state,
            string? faultReason,
            DateTimeOffset completed,
            bool isRecurring = false,
            int retryAttempt = 0,
            int? endedAttempt = null)
        {
            var jobId = new JobId();
            var typeName = $"JobType_{Guid.NewGuid():N}";

            await using var context = await factory.CreateDbContextAsync();
            var jobType = new JobType { Name = typeName };
            context.JobTypes.Add(jobType);
            await context.SaveChangesAsync();

            context.Jobs.Add(new Job
            {
                JobIdentifier = jobId.InnerId,
                JobTypeId = jobType.Id,
                JobTypeName = typeName,
                Description = "Seeded job",
                Created = BaseTime,
                Started = BaseTime,
                CurrentState = state,
                IsRecurringJob = isRecurring,
                Completed = completed,
                FaultReason = faultReason,
                RetryAttempt = retryAttempt,
                EndedAttempt = endedAttempt
            });
            await context.SaveChangesAsync();

            return jobId;
        }

        private static async Task<Job> GetJob(SqliteDbContextFactory factory, JobId jobId)
        {
            await using var context = await factory.CreateDbContextAsync();
            return await context.Jobs.AsNoTracking().SingleAsync(j => j.JobIdentifier == jobId.InnerId);
        }

        private static readonly DateTimeOffset HungAt = BaseTime.AddHours(1);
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
}
