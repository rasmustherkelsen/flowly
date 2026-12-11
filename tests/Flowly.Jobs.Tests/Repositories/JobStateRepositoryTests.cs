using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Tests.Fakes;
using Flowly.Jobs.Telemetry;
using Flowly.Jobs.Tests.Helpers;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Tests.Repositories;

public class JobStateRepositoryTests
{
    public class FlowlysysCreateJobStateMessage
    {
        [Fact]
        public async Task WhenJobAlreadyExists_KeepsExistingJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            var typeName = UniqueTypeName();
            var message = new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, typeName, "desc", BaseTime);
            await jobStateRepository.CreateJobState(message);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(1), 0));

            await jobStateRepository.CreateJobState(message);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task StoresJobWithCorrectProperties()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
        public async Task StoresStartDeadlineInUtc()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            var startBefore = new DateTimeOffset(2025, 1, 2, 14, 0, 0, TimeSpan.FromHours(2));

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, UniqueTypeName(), "desc", DateTime.UtcNow, startBefore));

            var job = await GetJob(factory, jobId);
            Assert.Equal(startBefore, job.StartBefore);
            Assert.Equal(TimeSpan.Zero, job.StartBefore!.Value.Offset);
        }

        [Fact]
        public async Task StoresSubmitterAndCorrelationId()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(
                jobId,
                UniqueTypeName(),
                "desc",
                DateTime.UtcNow,
                SubmittedBy: "user-1",
                CorrelationId: "batch-1"));

            var job = await GetJob(factory, jobId);
            Assert.Equal("user-1", job.SubmittedBy);
            Assert.Equal("batch-1", job.CorrelationId);
        }

        [Fact]
        public async Task WithoutSubmitterAndCorrelationId_StoresNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, UniqueTypeName(), "desc", DateTime.UtcNow));

            var job = await GetJob(factory, jobId);
            Assert.Null(job.SubmittedBy);
            Assert.Null(job.CorrelationId);
        }

        [Fact]
        public async Task WithTooLongOrBlankSubmitterAndCorrelationId_StoresTheJobWithoutThem()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(
                jobId,
                UniqueTypeName(),
                "desc",
                DateTime.UtcNow,
                SubmittedBy: new string('u', JobSubmitOptions.SubmittedByMaxLength + 1),
                CorrelationId: " "));

            var job = await GetJob(factory, jobId);
            Assert.Null(job.SubmittedBy);
            Assert.Null(job.CorrelationId);
        }

        [Fact]
        public async Task WithControlCharacterInSubmitterAndNonAsciiCorrelationId_StoresTheJobWithoutThem()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(
                jobId,
                UniqueTypeName(),
                "desc",
                DateTime.UtcNow,
                SubmittedBy: "user\01",
                CorrelationId: "batch-é"));

            var job = await GetJob(factory, jobId);
            Assert.Null(job.SubmittedBy);
            Assert.Null(job.CorrelationId);
        }

        [Fact]
        public async Task SetsInitialStateToCreated()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var typeName = UniqueTypeName();

            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(new JobId(), typeName, "desc", DateTime.UtcNow));
            await repository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(new JobId(), typeName, "desc", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var count = await context.JobTypes.CountAsync(t => t.Name == typeName);
            Assert.Equal(1, count);
        }

        [Fact]
        public async Task WhenJobTypeIsCreatedConcurrently_StoresJobWithExistingJobType()
        {
            var runBeforeCommandInterceptor = new RunBeforeCommandInterceptor("INSERT INTO \"JobTypes\"");
            using var factory = new SqliteDbContextFactory(runBeforeCommandInterceptor);
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            var typeName = UniqueTypeName();
            runBeforeCommandInterceptor.Action = () => InsertJobType(factory, typeName);

            await jobStateRepository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, typeName, "desc", BaseTime));

            Assert.Null(runBeforeCommandInterceptor.Action);
            Assert.Equal(await GetJobTypeId(factory, typeName), (await GetJob(factory, jobId)).JobTypeId);
        }
    }

    public class TryRecordTrigger
    {
        [Fact]
        public async Task RecordsTheTriggerOnTheRecurringJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            var triggered = WholeSecondsNow();

            var recorded = await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), triggered);

            Assert.True(recorded);
            Assert.Equal(triggered, (await GetRecurringJob(jobStateRepository, jobId)).Triggered);
        }

        [Fact]
        public async Task WithASnapshotThatAnotherHostHasAlreadyRecordedAgainst_RecordsNothingAndKeepsTheFirstTrigger()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            var snapshot = await GetRecurringJob(jobStateRepository, jobId);
            var firstTriggered = WholeSecondsNow();

            var first = await jobStateRepository.TryRecordTrigger(snapshot, firstTriggered);
            var second = await jobStateRepository.TryRecordTrigger(snapshot, DateTimeOffset.UtcNow);

            Assert.True(first);
            Assert.False(second);
            Assert.Equal(firstTriggered, (await GetRecurringJob(jobStateRepository, jobId)).Triggered);
        }

        [Fact]
        public async Task WithSeveralHostsRecordingAtOnce_RecordsExactlyOne()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            var snapshot = await GetRecurringJob(jobStateRepository, jobId);

            var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => jobStateRepository.TryRecordTrigger(snapshot, DateTimeOffset.UtcNow)));

            Assert.Single(results, recorded => recorded);
        }

        [Fact]
        public async Task WithAnExpiredTriggerInTheSnapshot_RecordsTheNewTrigger()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), DateTimeOffset.UtcNow.AddMinutes(-10));
            var triggered = WholeSecondsNow();

            var recorded = await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), triggered);

            Assert.True(recorded);
            Assert.Equal(triggered, (await GetRecurringJob(jobStateRepository, jobId)).Triggered);
        }

        [Fact]
        public async Task WithASnapshotThatPredatesARecordedStart_RecordsNothing()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            var snapshot = await GetRecurringJob(jobStateRepository, jobId);
            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));

            var recorded = await jobStateRepository.TryRecordTrigger(snapshot, DateTimeOffset.UtcNow);

            Assert.False(recorded);
            Assert.Null((await GetRecurringJob(jobStateRepository, jobId)).Triggered);
        }

        [Fact]
        public async Task WithASnapshotThatPredatesARecordedCompletion_RecordsNothing()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: BaseTime);
            var snapshot = await GetRecurringJob(jobStateRepository, jobId);
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), null));

            Assert.False(await jobStateRepository.TryRecordTrigger(snapshot, DateTimeOffset.UtcNow));
        }

        [Fact]
        public async Task WithAJobThatIsNotRecurring_RecordsNothing()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            var snapshot = new RecurringJob(jobId.InnerId, "JobType", "desc", "* * * * *", DateTimeOffset.UtcNow, null, null);

            Assert.False(await jobStateRepository.TryRecordTrigger(snapshot, DateTimeOffset.UtcNow));
        }

        [Fact]
        public async Task WhenTheRunStarts_ClearsTheTrigger()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), DateTimeOffset.UtcNow);

            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));

            Assert.Null((await GetRecurringJob(jobStateRepository, jobId)).Triggered);
        }

        [Fact]
        public async Task WhenTheRecurringJobIsRegisteredAgain_ClearsTheTrigger()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, isRecurring: true);
            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), DateTimeOffset.UtcNow);

            await jobStateRepository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", DateTime.UtcNow, "0 2 * * *"),
                new JobId());

            Assert.Null((await GetRecurringJob(jobStateRepository, jobId)).Triggered);
        }

        [Fact]
        public async Task WithATriggerRecordedBeforeTheStart_MakesTheJobNotPendingAndNotDueWhileRunning()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), DateTimeOffset.UtcNow);
            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));

            var recurringJob = await GetRecurringJob(jobStateRepository, jobId);

            Assert.False(recurringJob.IsTriggerPending(DateTimeOffset.UtcNow));
            Assert.False(recurringJob.IsDue());
        }

        [Fact]
        public async Task WithAnExpiredTriggerInTheSnapshot_KeepsTheFirstTrigger()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            var firstTriggered = WholeSecondsNow().AddMinutes(-10);
            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), firstTriggered);

            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), WholeSecondsNow());

            Assert.Equal(firstTriggered, (await GetJob(factory, jobId)).FirstTriggered);
        }

        [Fact]
        public async Task WhenTheRunStarts_ClearsTheFirstTrigger()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await jobStateRepository.TryRecordTrigger(await GetRecurringJob(jobStateRepository, jobId), WholeSecondsNow());

            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));

            Assert.Null((await GetJob(factory, jobId)).FirstTriggered);
        }

        private static DateTimeOffset WholeSecondsNow()
            => new(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);

        private static async Task<RecurringJob> GetRecurringJob(JobStateRepository jobStateRepository, JobId jobId)
            => (await jobStateRepository.GetRecurringJobs()).Single(x => x.JobId == jobId.InnerId);
    }

    public class FlowlysysCreateRecurringJobStateMessage
    {
        [Fact]
        public async Task WhenJobTypeIsCreatedConcurrently_StoresRecurringJobWithExistingJobType()
        {
            var runBeforeCommandInterceptor = new RunBeforeCommandInterceptor("INSERT INTO \"JobTypes\"");
            using var factory = new SqliteDbContextFactory(runBeforeCommandInterceptor);
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            var typeName = UniqueTypeName();
            runBeforeCommandInterceptor.Action = () => InsertJobType(factory, typeName);

            await jobStateRepository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", BaseTime, "0 2 * * *"),
                jobId);

            Assert.Null(runBeforeCommandInterceptor.Action);
            Assert.Equal(await GetJobTypeId(factory, typeName), (await GetJob(factory, jobId)).JobTypeId);
        }

        [Fact]
        public async Task WhenJobTypeDoesNotExist_CreatesNewRecurringJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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

        [Fact]
        public async Task WhenJobTypeDoesNotExist_ReturnsTheGivenJobId()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            var storedJobId = await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(UniqueTypeName(), "desc", DateTime.UtcNow, "0 1 * * *"),
                jobId);

            Assert.Equal(jobId, storedJobId);
        }

        [Fact]
        public async Task WhenJobTypeAlreadyExists_ReturnsTheExistingJobId()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var typeName = UniqueTypeName();
            var originalJobId = new JobId();
            await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", DateTime.UtcNow, "0 1 * * *"),
                originalJobId);

            var storedJobId = await repository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", DateTime.UtcNow, "0 3 * * *"),
                new JobId());

            Assert.Equal(originalJobId, storedJobId);
        }

        [Fact]
        public async Task StoresTheFailureDetectionSettings()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await jobStateRepository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(UniqueTypeName(), "desc", BaseTime, "0 2 * * *", 3600, 600, false),
                jobId);

            var job = await GetJob(factory, jobId);
            Assert.Equal(3600, job.MaxRunDurationSeconds);
            Assert.Equal(600, job.StartGracePeriodSeconds);
            Assert.False(job.Enabled);
        }

        [Fact]
        public async Task WhenTheRecurringJobExists_ReplacesTheFailureDetectionSettings()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var typeName = UniqueTypeName();
            var jobId = await jobStateRepository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", BaseTime, "0 2 * * *", 3600, 600, false),
                new JobId());

            await jobStateRepository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(typeName, "desc", BaseTime, "0 2 * * *"),
                new JobId());

            var job = await GetJob(factory, jobId);
            Assert.Null(job.MaxRunDurationSeconds);
            Assert.Null(job.StartGracePeriodSeconds);
            Assert.True(job.Enabled);
        }
    }

    public class FlowlysysUpdateJobStateMessage
    {
        [Fact]
        public async Task WithStarted_SetsStartedTimestampAndRetryAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
        public async Task WithStarted_OfAttemptWhoseFailureWasReported_KeepsFailureAndRecordsStart()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(1), "real reason", 0));

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("real reason", job.FaultReason);
            Assert.Equal(BaseTime.AddSeconds(1), job.Completed);
            Assert.Equal(BaseTime, job.Started);
            Assert.Equal(0, job.EndedAttempt);
        }

        [Fact]
        public async Task WithStarted_OfAttemptWhoseCompletionWasReported_KeepsCompletion()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 1));
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 1));

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Equal(BaseTime.AddSeconds(1), job.Completed);
            Assert.Equal(BaseTime, job.Started);
            Assert.Equal(1, job.RetryAttempt);
        }

        [Fact]
        public async Task WithStarted_OfEarlierAttemptThanReportedEnd_RecordsStartOfLatestAttemptOnly()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(9), "real reason", 2));

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(1), 1));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 2));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("real reason", job.FaultReason);
            Assert.Equal(BaseTime.AddSeconds(2), job.Started);
            Assert.Equal(2, job.RetryAttempt);
        }

        [Theory]
        [InlineData(JobState.Completed)]
        [InlineData(JobState.Failed)]
        public async Task WithStarted_OfLaterAttemptThanReportedEnd_StartsJob(JobState reportedEnd)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));
            await ReportEnd(jobStateRepository, jobId, reportedEnd, BaseTime.AddSeconds(1), 0);

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Equal(BaseTime.AddSeconds(2), job.Started);
            Assert.Null(job.FaultReason);
            Assert.Equal(1, job.RetryAttempt);
        }

        [Fact]
        public async Task WithStarted_OfEarlierAttemptThanRecordedStart_KeepsLaterAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 2));

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(3), 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Equal(BaseTime.AddSeconds(2), job.Started);
            Assert.Equal(2, job.RetryAttempt);
        }

        [Fact]
        public async Task WithStarted_OfSameAttemptWithoutReportedEnd_StartsAgain()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 1));

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(5), 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Equal(BaseTime.AddSeconds(5), job.Started);
        }

        [Fact]
        public async Task WithStarted_OfSameAttemptAfterJobWasMarkedAsHung_StartsAgain()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow.AddHours(-1), 1));
            await jobStateRepository.FailHungJobs(TimeSpan.FromMinutes(30));

            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Null(job.Completed);
        }

        [Theory]
        [InlineData(JobState.Completed)]
        [InlineData(JobState.Failed)]
        public async Task WithStarted_AfterEndReportedWithoutAttempt_StartsJob(JobState reportedEnd)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await ReportEnd(jobStateRepository, jobId, reportedEnd, BaseTime.AddSeconds(1), null);

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Null(job.EndedAttempt);
            Assert.Equal(reportedEnd == JobState.Failed ? "real reason" : null, job.FaultReason);
        }

        [Fact]
        public async Task WithStarted_OfRecurringJob_StartsJobWhateverTheEndedAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, isRecurring: true, started: BaseTime, completed: BaseTime.AddSeconds(1), endedAttempt: 3);

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Equal(BaseTime.AddSeconds(2), job.Started);
        }

        [Fact]
        public async Task WithRecurringJobRunningRepeatedly_RecordsEveryRunAndIsNotDueWhileRunning()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await jobStateRepository.CreateRecurringJobState(
                new Flowly.Jobs.Messages.FlowlysysCreateRecurringJobStateMessage(UniqueTypeName(), "desc", DateTime.UtcNow.AddDays(-1), "* * * * *"),
                jobId);

            for (var run = 0; run < 3; run++)
            {
                await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));
                await jobStateRepository.UpdateJobState(Completed(jobId, DateTime.UtcNow, null));
            }

            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Null(job.EndedAttempt);
            Assert.False(Assert.Single(await jobStateRepository.GetRecurringJobs()).IsDue());
        }

        [Fact]
        public async Task WithCompleted_SetsEndedAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 2));

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 2));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Equal(2, job.EndedAttempt);
        }

        [Fact]
        public async Task WithCompleted_OfEarlierAttemptThanRecordedStart_KeepsJobStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 1));

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
            Assert.Null(job.EndedAttempt);
        }

        [Fact]
        public async Task WithCompleted_OfEarlierAttemptThanReportedFailure_KeepsFailure()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(2), "real reason", 1));

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("real reason", job.FaultReason);
            Assert.Equal(1, job.EndedAttempt);
        }

        [Fact]
        public async Task WithCompleted_OfAttemptWhoseFailureWasReported_CompletesJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(1), "real reason", 1));

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(2), 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Equal(BaseTime.AddSeconds(2), job.Completed);
        }

        [Fact]
        public async Task WithCompleted_WithoutAttempt_CompletesJobWhateverTheRecordedAttempts()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(1), "real reason", 1));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 2));

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(3), null));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Equal(1, job.EndedAttempt);
        }

        [Theory]
        [InlineData(JobState.Started)]
        [InlineData(JobState.Completed)]
        public async Task WhenJobIsMarkedAsHungConcurrently_AppliesUpdateAndClearsFaultReason(JobState state)
        {
            var runBeforeCommandInterceptor = new RunBeforeCommandInterceptor("UPDATE \"Jobs\"");
            using var factory = new SqliteDbContextFactory(runBeforeCommandInterceptor);
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-1));
            runBeforeCommandInterceptor.Action = () => jobStateRepository.FailHungJobs(TimeSpan.FromMinutes(30));

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, state, DateTime.UtcNow, EndedAttempt: state == JobState.Completed ? 0 : null));

            Assert.Null(runBeforeCommandInterceptor.Action);
            var job = await GetJob(factory, jobId);
            Assert.Equal(state, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Equal(state == JobState.Completed, job.Completed.HasValue);
        }

        [Fact]
        public async Task WhenJobRowNeverAppears_Throws()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobStateRepository.UpdateJobState(Started(new JobId(), BaseTime, 0)));
        }

        [Fact]
        public async Task WhenJobRowDoesNotExistYet_ThrowsImmediatelyAndRetryAfterCreationAppliesUpdate()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0)));
            await jobStateRepository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, UniqueTypeName(), "desc", BaseTime.AddSeconds(-1)));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WithRecurringJob_DelayedStartAfterItsCompletion_KeepsJobCompleted()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(5), null));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Equal(BaseTime.AddSeconds(5), job.Completed);
            Assert.Equal(BaseTime, job.Started);
        }

        [Fact]
        public async Task WithRecurringJob_DelayedCompletionAfterNextRunStarted_KeepsJobStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(60), 0));

            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(5), null));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.Completed);
        }

        [Fact]
        public async Task WithRecurringJob_DelayedFailureAfterNextRunStarted_KeepsJobStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(60), 0));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(5), "real reason", null));

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WithRecurringJob_RunsDeliveredOutOfOrder_EndsInStateOfLatestRun()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(60), 0));
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(5), null));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime, 0));
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(65), null));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Equal(BaseTime.AddSeconds(65), job.Completed);
        }

        [Theory]
        [MemberData(nameof(StateMessagesOfOneJob))]
        public async Task WithStateMessagesOfOneJobInAnyOrder_EndsInTheSameState(string scenario, JobState expectedState, string? expectedFaultReason, int expectedRetryAttempt)
        {
            foreach (var order in Permutations(StateMessageScenarios[scenario]))
            {
                using var factory = new SqliteDbContextFactory();
                var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
                var jobId = await SeedJob(factory);

                foreach (var stateMessage in order)
                {
                    await stateMessage(jobStateRepository, jobId);
                }

                var job = await GetJob(factory, jobId);
                Assert.Equal(expectedState, job.CurrentState);
                Assert.Equal(expectedFaultReason, job.FaultReason);
                Assert.Equal(expectedRetryAttempt, job.RetryAttempt);
                Assert.NotNull(job.Started);
                Assert.Equal(expectedState == JobState.Started, job.Completed is null);
            }
        }

        public static TheoryData<string, JobState, string?, int> StateMessagesOfOneJob => new()
        {
            { "failure", JobState.Failed, "real reason", 0 },
            { "completion", JobState.Completed, null, 0 },
            { "completion after retries", JobState.Completed, null, 2 },
            { "failure after retries", JobState.Failed, "real reason", 1 },
            { "failure and completion of a redelivered attempt", JobState.Completed, null, 0 },
            { "completion and failure of a redelivered attempt", JobState.Completed, null, 0 },
            { "completed attempt delivered twice, the second retried and failed", JobState.Failed, "real reason", 1 },
            { "failed attempt delivered twice, the second retried and still running", JobState.Started, null, 1 }
        };

        [Fact]
        public async Task WithStarted_SecondLateStartAfterRealFailure_KeepsFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-1));
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started));

            Assert.Equal(started, (await GetJob(factory, jobId)).Started);
        }

        [Fact]
        public async Task WithCompleted_KeepsStartedTimestampAndRetryAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                repository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Failed, DateTime.UtcNow)));
        }
    }

    public class UpdateJobFailed
    {
        [Fact]
        public async Task OnlyIfCreated_FailsCreatedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, JobStateRepository.StartDeadlineMissedFaultReason, BaseTime, OnlyIfCreated: true));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal(JobStateRepository.StartDeadlineMissedFaultReason, job.FaultReason);
        }

        [Theory]
        [InlineData(JobState.Started)]
        [InlineData(JobState.Completed)]
        public async Task OnlyIfCreated_KeepsJobThatLeftCreated(JobState state)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: state, started: DateTimeOffset.UtcNow);

            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, JobStateRepository.StartDeadlineMissedFaultReason, BaseTime, OnlyIfCreated: true));

            var job = await GetJob(factory, jobId);
            Assert.Equal(state, job.CurrentState);
            Assert.Null(job.FaultReason);
        }

        [Theory]
        [InlineData(JobStateRepository.StartDeadlineMissedFaultReason)]
        [InlineData(JobStateRepository.JobMessageNotSentFaultReason + ": timeout")]
        public async Task OnlyIfCreated_LeavesJobCorrectableByLateStart(string faultReason)
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, faultReason, BaseTime, OnlyIfCreated: true));

            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(1), 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Null(job.Completed);
        }

        [Fact]
        public async Task SetsStateToFailed()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            await repository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "err", DateTime.UtcNow));

            await using var context = await factory.CreateDbContextAsync();
            var job = await context.Jobs.SingleAsync(j => j.JobIdentifier == jobId.InnerId);
            Assert.NotNull(job.Completed);
        }

        [Fact]
        public async Task WithAttempt_SetsEndedAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "real reason", 2));

            Assert.Equal(2, (await GetJob(factory, jobId)).EndedAttempt);
        }

        [Fact]
        public async Task BeforeStartOfTheAttempt_FailsJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "real reason", 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("real reason", job.FaultReason);
            Assert.Null(job.Started);
        }

        [Fact]
        public async Task OfEarlierAttemptThanRecordedStart_KeepsJobStarted()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 1));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(1), "real reason", 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Null(job.Completed);
        }

        [Fact]
        public async Task OfEarlierAttemptThanReportedFailure_KeepsReportedFailure()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(2), "later reason", 1));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(1), "earlier reason", 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal("later reason", job.FaultReason);
            Assert.Equal(1, job.EndedAttempt);
        }

        [Fact]
        public async Task OfAttemptWhoseCompletionWasReported_KeepsCompletion()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 0));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(2), "real reason", 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Completed, job.CurrentState);
            Assert.Null(job.FaultReason);
            Assert.Equal(BaseTime.AddSeconds(1), job.Completed);
        }

        [Fact]
        public async Task OfLaterAttemptThanReportedCompletion_FailsJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 0));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(2), "real reason", 1));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal(1, job.EndedAttempt);
        }

        [Fact]
        public async Task WithoutAttempt_FailsJobWhateverTheRecordedAttempts()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(1), 1));
            await jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(2), 2));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(3), "real reason", null));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("real reason", job.FaultReason);
            Assert.Equal(1, job.EndedAttempt);
        }

        [Fact]
        public async Task WithFaultReasonLongerThanColumn_StoresStartOfFaultReason()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            var faultReason = new string('x', Job.FaultReasonMaxLength) + "tail";

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, faultReason, 0));

            Assert.Equal(faultReason[..Job.FaultReasonMaxLength], (await GetJob(factory, jobId)).FaultReason);
        }

        [Fact]
        public async Task WithFaultReasonLongerThanColumn_DoesNotSplitSurrogatePair()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            var faultReason = new string('x', Job.FaultReasonMaxLength - 1) + "\U0001F600";

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, faultReason, 0));

            Assert.Equal(new string('x', Job.FaultReasonMaxLength - 1), (await GetJob(factory, jobId)).FaultReason);
        }

        [Fact]
        public async Task WhenJobRowNeverAppears_Throws()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobStateRepository.UpdateJobFailed(Failed(new JobId(), BaseTime, "real reason", 0)));
        }

        [Fact]
        public async Task WhenJobRowDoesNotExistYet_ThrowsImmediatelyAndRetryAfterCreationFailsJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "real reason", 0)));
            await jobStateRepository.CreateJobState(new Flowly.Jobs.Messages.FlowlysysCreateJobStateMessage(jobId, UniqueTypeName(), "desc", BaseTime.AddSeconds(-1)));
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "real reason", 0));

            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsStartedTimestampAndRetryAttempt()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            var started = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, JobState.Started, started, RetryAttempt: 2));

            await jobStateRepository.UpdateJobFailed(new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "err", started.AddMinutes(1)));

            var job = await GetJob(factory, jobId);
            Assert.Equal(started, job.Started);
            Assert.Equal(2, job.RetryAttempt);
        }

        [Fact]
        public async Task WhenTheJobFails_RaisesOneFailureEventWithTheKind()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName);

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "err", 2) with { FailureKind = JobFailureKinds.Handler });

            Assert.Equal([new FakeJobFailureEvents.RecordedFailure(jobId.InnerId, typeName, JobFailureKinds.Handler, false, 2)], jobFailureEvents.Failures);
        }

        [Fact]
        public async Task WhenTheJobHasAlreadyFailed_RaisesNoFurtherEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory);
            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "err", 0) with { FailureKind = JobFailureKinds.Handler });

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(1), "later err", 1) with { FailureKind = JobFailureKinds.Handler });

            Assert.Single(jobFailureEvents.Failures);
            Assert.Equal("later err", (await GetJob(factory, jobId)).FaultReason);
        }

        [Fact]
        public async Task WithoutAFailureKind_RaisesTheEventWithTheUnknownKind()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory);

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "err", null));

            Assert.Equal(JobFailureKinds.Unknown, Assert.Single(jobFailureEvents.Failures).FailureKind);
        }

        [Fact]
        public async Task ForARecurringJob_RaisesTheEventAsRecurring()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: BaseTime.AddMinutes(-1));

            await jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime, "err", null) with { FailureKind = JobFailureKinds.Handler });

            Assert.True(Assert.Single(jobFailureEvents.Failures).Recurring);
        }

        [Fact]
        public async Task OnlyIfCreated_ForAJobThatLeftCreated_RaisesNoEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory, state: JobState.Started, started: BaseTime);

            await jobStateRepository.UpdateJobFailed(
                new Flowly.Jobs.Messages.FlowlysysJobFailedMessage(jobId, "err", BaseTime, OnlyIfCreated: true, FailureKind: JobFailureKinds.SendFailed));

            Assert.Empty(jobFailureEvents.Failures);
        }
    }

    public class RemoveCompletedJobsOlderThan
    {
        [Fact]
        public async Task RemovesCompletedJobOlderThanThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsCompletedJobWithinThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddMinutes(-5));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsRecurringCompletedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2), isRecurring: true);

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsFailedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task RemovesCustomStateAndAliveStatusOfRemovedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2));
            await SeedRelatedRows(factory, jobId);

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            Assert.Equal((false, false), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task KeepsCustomStateAndAliveStatusOfKeptJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));
            await SeedRelatedRows(factory, jobId);

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            Assert.Equal((true, true), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task KeepsCustomStateAndAliveStatusWithoutJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await SeedRelatedRows(factory, jobId);

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            Assert.Equal((true, true), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task RemovesEveryExpiredJobBeyondOneBatch()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            for (var i = 0; i < 1001; i++)
                await SeedRelatedRows(factory, await SeedJob(factory, typeName: "BatchJobType", state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2)));

            await repository.RemoveCompletedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.Jobs.AnyAsync());
            Assert.False(await context.CustomJobStates.AnyAsync());
            Assert.False(await context.JobAliveStatuses.AnyAsync());
        }
    }

    public class RemoveFailedJobsOlderThan
    {
        [Fact]
        public async Task RemovesFailedJobOlderThanThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsFailedJobWithinThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddMinutes(-5));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsRecurringFailedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2), isRecurring: true);

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task KeepsCompletedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.Jobs.AnyAsync(j => j.JobIdentifier == jobId.InnerId));
        }

        [Fact]
        public async Task RemovesCustomStateAndAliveStatusOfRemovedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));
            await SeedRelatedRows(factory, jobId);

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            Assert.Equal((false, false), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task KeepsCustomStateAndAliveStatusOfKeptJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Completed, completed: DateTimeOffset.UtcNow.AddDays(-2));
            await SeedRelatedRows(factory, jobId);

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            Assert.Equal((true, true), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task KeepsCustomStateAndAliveStatusWithoutJob()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await SeedRelatedRows(factory, jobId);

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            Assert.Equal((true, true), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task RemovesEveryExpiredJobBeyondOneBatch()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            for (var i = 0; i < 1001; i++)
                await SeedRelatedRows(factory, await SeedJob(factory, typeName: "BatchJobType", state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2)));

            await repository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.Jobs.AnyAsync());
            Assert.False(await context.CustomJobStates.AnyAsync());
            Assert.False(await context.JobAliveStatuses.AnyAsync());
        }
    }

    public class RemoveOrphanedJobAliveStatusesOlderThan
    {
        [Fact]
        public async Task RemovesAliveStatusWithoutJobOlderThanThreshold()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddHours(-1));

            await jobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan.FromMinutes(30));

            Assert.False((await RelatedRows(factory, jobId)).AliveStatus);
        }

        [Fact]
        public async Task KeepsRecentAliveStatusWithoutJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddMinutes(-10));

            await jobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan.FromMinutes(30));

            Assert.True((await RelatedRows(factory, jobId)).AliveStatus);
        }

        [Fact]
        public async Task KeepsFutureAliveStatusWithoutJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = new JobId();
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddHours(2));

            await jobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan.FromMinutes(30));

            Assert.True((await RelatedRows(factory, jobId)).AliveStatus);
        }

        [Fact]
        public async Task KeepsOldAliveStatusOfExistingJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddDays(-2));

            await jobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan.FromMinutes(30));

            Assert.True((await RelatedRows(factory, jobId)).AliveStatus);
        }

        [Fact]
        public async Task WithSeveralAliveStatuses_RemovesOnlyOldOnesWithoutJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var oldOrphanJobId = new JobId();
            var recentOrphanJobId = new JobId();
            var existingJobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await SeedAliveStatus(factory, oldOrphanJobId, DateTimeOffset.UtcNow.AddHours(-1));
            await SeedAliveStatus(factory, recentOrphanJobId, DateTimeOffset.UtcNow.AddMinutes(-10));
            await SeedAliveStatus(factory, existingJobId, DateTimeOffset.UtcNow.AddHours(-1));

            await jobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan.FromMinutes(30));

            await using var context = await factory.CreateDbContextAsync();
            var remaining = await context.JobAliveStatuses.Select(x => x.JobIdentifier).ToListAsync();
            Assert.Equal(new HashSet<Guid> { recentOrphanJobId.InnerId, existingJobId.InnerId }, remaining.ToHashSet());
        }

        [Fact]
        public async Task AfterRetentionDeletedTheJob_RemovesAliveStatusRecreatedByALateAliveSignal()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobAliveStatusRepository = new JobAliveStatusRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Failed, completed: DateTimeOffset.UtcNow.AddDays(-2));
            await jobStateRepository.RemoveFailedJobsOlderThan(TimeSpan.FromDays(1));
            await jobAliveStatusRepository.SetJobAliveStatus(jobId, DateTimeOffset.UtcNow.AddHours(-1));

            await jobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan.FromMinutes(30));

            Assert.False((await RelatedRows(factory, jobId)).AliveStatus);
        }
    }

    public class GetRecurringJobs
    {
        [Fact]
        public async Task ReturnsOnlyRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
            await SeedJob(factory, isRecurring: true);
            await SeedJob(factory);

            var results = await repository.GetRecurringJobs();

            Assert.Single(results);
        }

        [Fact]
        public async Task MapsAllPropertiesCorrectly()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddMinutes(-31));

            await jobStateRepository.FailHungJobs(Threshold);

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal("Hung job", job.FaultReason);
            Assert.NotNull(job.Completed);
            Assert.Null(job.EndedAttempt);
        }

        [Fact]
        public async Task KeepsLongRunningJobWithCurrentAliveSignal()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddMinutes(-5));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddDays(-1));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsJobWaitingForDelayedRetryWithAliveTimestampInTheFuture()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddHours(4));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task FailsJobStartedBeforeThresholdWithoutAliveStatus()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddMinutes(-31));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Failed, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsRecentlyStartedJobWithoutAliveStatus()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddMinutes(-29));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task IgnoresAliveSignalOfOtherJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);
            await SeedAliveStatus(factory, jobId, DateTimeOffset.UtcNow.AddDays(-2));

            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(JobState.Created, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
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
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await jobStateRepository.FailHungJobs(Threshold);

            await jobStateRepository.UpdateJobState(new Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage(jobId, lateState, DateTime.UtcNow));
            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal(lateState, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task RaisesAHungFailureEventPerFailedJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));

            await jobStateRepository.FailHungJobs(Threshold);
            await jobStateRepository.FailHungJobs(Threshold);

            Assert.Equal([new FakeJobFailureEvents.RecordedFailure(jobId.InnerId, typeName, JobFailureKinds.Hung, false, null)], jobFailureEvents.Failures);
        }

        [Fact]
        public async Task WhenAHungJobCompletesDirectly_RaisesOneRecoveryEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, state: JobState.Started, started: DateTimeOffset.UtcNow.AddHours(-2));
            await jobStateRepository.FailHungJobs(Threshold);

            await jobStateRepository.UpdateJobState(Completed(jobId, DateTime.UtcNow, 0));
            await jobStateRepository.UpdateJobState(Completed(jobId, DateTime.UtcNow.AddSeconds(1), 0));

            Assert.Equal(JobState.Completed, (await GetJob(factory, jobId)).CurrentState);
            Assert.Equal([new FakeJobFailureEvents.RecoveredJob(jobId.InnerId, typeName, false)], jobFailureEvents.Recoveries);
        }
    }

    private static readonly Dictionary<string, Func<JobStateRepository, JobId, Task>[]> StateMessageScenarios = new()
    {
        ["failure"] = [StartedAt(0, 0), FailedAt(1, 0)],
        ["completion"] = [StartedAt(0, 0), CompletedAt(1, 0)],
        ["completion after retries"] = [StartedAt(0, 0), StartedAt(1, 1), StartedAt(2, 2), CompletedAt(3, 2)],
        ["failure after retries"] = [StartedAt(0, 0), StartedAt(1, 1), FailedAt(2, 1)],
        ["failure and completion of a redelivered attempt"] = [StartedAt(0, 0), FailedAt(1, 0), StartedAt(2, 0), CompletedAt(3, 0)],
        ["completion and failure of a redelivered attempt"] = [StartedAt(0, 0), CompletedAt(1, 0), StartedAt(2, 0), FailedAt(3, 0)],
        ["completed attempt delivered twice, the second retried and failed"] = [StartedAt(0, 0), CompletedAt(1, 0), StartedAt(2, 0), StartedAt(3, 1), FailedAt(4, 1)],
        ["failed attempt delivered twice, the second retried and still running"] = [StartedAt(0, 0), FailedAt(1, 0), StartedAt(2, 0), StartedAt(3, 1)]
    };

    private static Func<JobStateRepository, JobId, Task> StartedAt(int second, int attempt)
        => (jobStateRepository, jobId) => jobStateRepository.UpdateJobState(Started(jobId, BaseTime.AddSeconds(second), attempt));

    private static Func<JobStateRepository, JobId, Task> CompletedAt(int second, int attempt)
        => (jobStateRepository, jobId) => jobStateRepository.UpdateJobState(Completed(jobId, BaseTime.AddSeconds(second), attempt));

    private static Func<JobStateRepository, JobId, Task> FailedAt(int second, int attempt)
        => (jobStateRepository, jobId) => jobStateRepository.UpdateJobFailed(Failed(jobId, BaseTime.AddSeconds(second), "real reason", attempt));

    private static IEnumerable<T[]> Permutations<T>(T[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }

        for (var i = 0; i < items.Length; i++)
        {
            foreach (var rest in Permutations(items.Where((_, index) => index != i).ToArray()))
            {
                yield return [items[i], ..rest];
            }
        }
    }

    private static readonly DateTime BaseTime = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage Started(JobId jobId, DateTime timeStamp, int retryAttempt)
        => new(jobId, JobState.Started, timeStamp, retryAttempt);

    private static Flowly.Jobs.Messages.FlowlysysUpdateJobStateMessage Completed(JobId jobId, DateTime timeStamp, int? endedAttempt)
        => new(jobId, JobState.Completed, timeStamp, EndedAttempt: endedAttempt);

    private static Flowly.Jobs.Messages.FlowlysysJobFailedMessage Failed(JobId jobId, DateTime timeStamp, string faultReason, int? endedAttempt)
        => new(jobId, faultReason, timeStamp, endedAttempt);

    private static Task ReportEnd(JobStateRepository jobStateRepository, JobId jobId, JobState end, DateTime timeStamp, int? endedAttempt)
        => end == JobState.Completed
            ? jobStateRepository.UpdateJobState(Completed(jobId, timeStamp, endedAttempt))
            : jobStateRepository.UpdateJobFailed(Failed(jobId, timeStamp, "real reason", endedAttempt));

    public class FailJobsNotStartedBeforeDeadline
    {
        [Fact]
        public async Task FailsCreatedJobPastDeadlineAndGracePeriod()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, startBefore: DateTimeOffset.UtcNow.AddMinutes(-6));

            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal(JobStateRepository.StartDeadlineMissedFaultReason, job.FaultReason);
            Assert.NotNull(job.Completed);
            Assert.Null(job.EndedAttempt);
        }

        [Fact]
        public async Task KeepsCreatedJobWithinGracePeriod()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, startBefore: DateTimeOffset.UtcNow.AddMinutes(-4));

            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            Assert.Equal(JobState.Created, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsCreatedJobWithoutDeadline()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            Assert.Equal(JobState.Created, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsStartedJobPastDeadline()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, state: JobState.Started, started: DateTimeOffset.UtcNow, startBefore: DateTimeOffset.UtcNow.AddDays(-1));

            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task KeepsRecurringJobPastDeadline()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true, startBefore: DateTimeOffset.UtcNow.AddDays(-1));

            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            Assert.Equal(JobState.Created, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task LeavesFailedJobCorrectableByLateStart()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, startBefore: DateTimeOffset.UtcNow.AddDays(-1));
            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            await jobStateRepository.UpdateJobState(Started(jobId, DateTime.UtcNow, 0));

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Started, job.CurrentState);
            Assert.Null(job.FaultReason);
        }
        [Fact]
        public async Task RaisesAStartDeadlineFailureEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, startBefore: DateTimeOffset.UtcNow.AddMinutes(-6));

            await jobStateRepository.FailJobsNotStartedBeforeDeadline();

            Assert.Equal([new FakeJobFailureEvents.RecordedFailure(jobId.InnerId, typeName, JobFailureKinds.StartDeadline, false, null)], jobFailureEvents.Failures);
        }
    }

    public class FailOverranRecurringJobs
    {
        private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        [Fact]
        public async Task FailsARunPastTheDefaultMaximumAndRaisesAHungEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-31));

            await jobStateRepository.FailOverranRecurringJobs(Now);

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal(JobStateRepository.RecurringRunOverranFaultReason, job.FaultReason);
            Assert.Equal(Now, job.Completed);
            Assert.Equal([new FakeJobFailureEvents.RecordedFailure(jobId.InnerId, typeName, JobFailureKinds.Hung, true, null)], jobFailureEvents.Failures);
        }

        [Fact]
        public async Task KeepsARunWithinTheDefaultMaximum()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-29));

            await jobStateRepository.FailOverranRecurringJobs(Now);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
            Assert.Empty(jobFailureEvents.Failures);
        }

        [Fact]
        public async Task UsesTheConfiguredMaximumRunDuration()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var keptJobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-59), maxRunDurationSeconds: 3600);
            var failedJobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-11), maxRunDurationSeconds: 600);

            await jobStateRepository.FailOverranRecurringJobs(Now);

            Assert.Equal(JobState.Started, (await GetJob(factory, keptJobId)).CurrentState);
            Assert.Equal(JobState.Failed, (await GetJob(factory, failedJobId)).CurrentState);
        }

        [Fact]
        public async Task SkipsDisabledAndNonRecurringJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var disabledJobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: Now.AddHours(-2), enabled: false);
            var nonRecurringJobId = await SeedJob(factory, state: JobState.Started, started: Now.AddHours(-2));

            await jobStateRepository.FailOverranRecurringJobs(Now);

            Assert.Equal(JobState.Started, (await GetJob(factory, disabledJobId)).CurrentState);
            Assert.Equal(JobState.Started, (await GetJob(factory, nonRecurringJobId)).CurrentState);
            Assert.Empty(jobFailureEvents.Failures);
        }

        [Fact]
        public async Task WhenTheOverranRunCompletesLater_RaisesARecoveryEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-31));
            await jobStateRepository.FailOverranRecurringJobs(Now);

            await jobStateRepository.UpdateJobState(Completed(jobId, Now.AddMinutes(1).UtcDateTime, null));
            await jobStateRepository.UpdateJobState(Completed(jobId, Now.AddMinutes(2).UtcDateTime, null));

            Assert.Equal(JobState.Completed, (await GetJob(factory, jobId)).CurrentState);
            Assert.Equal([new FakeJobFailureEvents.RecoveredJob(jobId.InnerId, typeName, true)], jobFailureEvents.Recoveries);
        }

        [Fact]
        public async Task WithNonPositiveConfiguredDuration_FallsBackToDefaultMaximum()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-10), maxRunDurationSeconds: 0);

            await jobStateRepository.FailOverranRecurringJobs(Now);

            Assert.Equal(JobState.Started, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task WhenARunCompletesNormally_RaisesNoRecoveryEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory, isRecurring: true, state: JobState.Started, started: Now.AddMinutes(-5));

            await jobStateRepository.UpdateJobState(Completed(jobId, Now.UtcDateTime, null));

            Assert.Empty(jobFailureEvents.Recoveries);
        }
    }

    public class FailMissedRecurringJobs
    {
        private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        [Fact]
        public async Task FailsATriggerPastTheDefaultGracePeriodAndRaisesAMissedEvent()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var typeName = UniqueTypeName();
            var jobId = await SeedJob(factory, typeName: typeName, isRecurring: true, firstTriggered: Now.AddMinutes(-16), triggered: Now.AddMinutes(-1));

            await jobStateRepository.FailMissedRecurringJobs(Now);

            var job = await GetJob(factory, jobId);
            Assert.Equal(JobState.Failed, job.CurrentState);
            Assert.Equal(JobStateRepository.RecurringRunMissedFaultReason, job.FaultReason);
            Assert.Equal(Now, job.Completed);
            Assert.Null(job.Triggered);
            Assert.Null(job.FirstTriggered);
            Assert.Equal([new FakeJobFailureEvents.RecordedFailure(jobId.InnerId, typeName, JobFailureKinds.Missed, true, null)], jobFailureEvents.Failures);
        }

        [Fact]
        public async Task KeepsATriggerWithinTheDefaultGracePeriod()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var jobId = await SeedJob(factory, isRecurring: true, firstTriggered: Now.AddMinutes(-14));

            await jobStateRepository.FailMissedRecurringJobs(Now);

            Assert.Equal(Now.AddMinutes(-14), (await GetJob(factory, jobId)).FirstTriggered);
            Assert.Empty(jobFailureEvents.Failures);
        }

        [Fact]
        public async Task UsesTheConfiguredGracePeriod()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var keptJobId = await SeedJob(factory, isRecurring: true, firstTriggered: Now.AddMinutes(-29), startGracePeriodSeconds: 1800);
            var failedJobId = await SeedJob(factory, isRecurring: true, firstTriggered: Now.AddMinutes(-3), startGracePeriodSeconds: 120);

            await jobStateRepository.FailMissedRecurringJobs(Now);

            Assert.Equal(JobState.Created, (await GetJob(factory, keptJobId)).CurrentState);
            Assert.Equal(JobState.Failed, (await GetJob(factory, failedJobId)).CurrentState);
        }

        [Fact]
        public async Task SkipsJobsThatAreNotTriggeredOrDisabled()
        {
            using var factory = new SqliteDbContextFactory();
            var jobFailureEvents = new FakeJobFailureEvents();
            var jobStateRepository = new JobStateRepository(factory, jobFailureEvents);
            var untriggeredJobId = await SeedJob(factory, isRecurring: true);
            var disabledJobId = await SeedJob(factory, isRecurring: true, firstTriggered: Now.AddHours(-1), enabled: false);

            await jobStateRepository.FailMissedRecurringJobs(Now);

            Assert.Equal(JobState.Created, (await GetJob(factory, untriggeredJobId)).CurrentState);
            Assert.Equal(JobState.Created, (await GetJob(factory, disabledJobId)).CurrentState);
            Assert.Empty(jobFailureEvents.Failures);
        }
    }

    public class RemoveRecurringJob
    {
        [Fact]
        public async Task RemovesTheRecurringJobAndItsRelatedRows()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory, isRecurring: true);
            await SeedRelatedRows(factory, jobId);

            var removed = await jobStateRepository.RemoveRecurringJob(jobId.InnerId);

            Assert.True(removed);
            Assert.Empty(await jobStateRepository.GetRecurringJobs());
            Assert.Equal((false, false), await RelatedRows(factory, jobId));
        }

        [Fact]
        public async Task ForANonRecurringJob_RemovesNothing()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());
            var jobId = await SeedJob(factory);

            var removed = await jobStateRepository.RemoveRecurringJob(jobId.InnerId);

            Assert.False(removed);
            Assert.Equal(JobState.Created, (await GetJob(factory, jobId)).CurrentState);
        }

        [Fact]
        public async Task ForAnUnknownJob_ReturnsFalse()
        {
            using var factory = new SqliteDbContextFactory();
            var jobStateRepository = new JobStateRepository(factory, new FakeJobFailureEvents());

            Assert.False(await jobStateRepository.RemoveRecurringJob(Guid.NewGuid()));
        }
    }

    private static string UniqueTypeName() => $"JobType_{Guid.NewGuid():N}";

    private static async Task InsertJobType(SqliteDbContextFactory factory, string typeName)
    {
        await using var context = await factory.CreateDbContextAsync();
        context.JobTypes.Add(new JobType { Name = typeName });
        await context.SaveChangesAsync();
    }

    private static async Task<long> GetJobTypeId(SqliteDbContextFactory factory, string typeName)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.JobTypes.AsNoTracking().Where(t => t.Name == typeName).Select(t => t.Id).SingleAsync();
    }

    private static async Task<JobId> SeedJob(
        SqliteDbContextFactory factory,
        string? typeName = null,
        JobState state = JobState.Created,
        bool isRecurring = false,
        DateTimeOffset? started = null,
        DateTimeOffset? completed = null,
        string? faultReason = null,
        int? endedAttempt = null,
        JobId? jobId = null,
        DateTimeOffset? startBefore = null,
        DateTimeOffset? triggered = null,
        DateTimeOffset? firstTriggered = null,
        int? maxRunDurationSeconds = null,
        int? startGracePeriodSeconds = null,
        bool enabled = true)
    {
        jobId ??= new JobId();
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
            FaultReason = faultReason,
            EndedAttempt = endedAttempt,
            StartBefore = startBefore,
            Triggered = triggered,
            FirstTriggered = firstTriggered,
            MaxRunDurationSeconds = maxRunDurationSeconds,
            StartGracePeriodSeconds = startGracePeriodSeconds,
            Enabled = enabled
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

    private static async Task SeedRelatedRows(SqliteDbContextFactory factory, JobId jobId)
    {
        await using var context = await factory.CreateDbContextAsync();
        context.CustomJobStates.Add(new CustomJobState { JobIdentifier = jobId.InnerId, CustomState = "{}" });
        context.JobAliveStatuses.Add(new JobAliveStatus { JobIdentifier = jobId.InnerId, LastAliveTimestamp = DateTimeOffset.UtcNow.AddDays(-2) });
        await context.SaveChangesAsync();
    }

    private static async Task<(bool CustomState, bool AliveStatus)> RelatedRows(SqliteDbContextFactory factory, JobId jobId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return (
            await context.CustomJobStates.AnyAsync(x => x.JobIdentifier == jobId.InnerId),
            await context.JobAliveStatuses.AnyAsync(x => x.JobIdentifier == jobId.InnerId));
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
