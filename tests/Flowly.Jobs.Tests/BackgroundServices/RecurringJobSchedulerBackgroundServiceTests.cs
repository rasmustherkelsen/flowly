using Flowly.Jobs.BackgroundServices;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Senders;
using Flowly.Jobs.Tests.Fakes;
using Flowly.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flowly.Jobs.Tests.BackgroundServices;

public class RecurringJobSchedulerBackgroundServiceTests
{
    public class ExecuteAsync
    {
        [Fact]
        public async Task SubmitsDueRecurringJob()
        {
            using var cts = new CancellationTokenSource();
            var jobId = Guid.NewGuid();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob(jobId)] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(repository, invoker).ExecuteAsync(cts.Token));

            var submitted = Assert.Single(invoker.SubmittedJobs);
            Assert.Equal(jobId, submitted.JobId);
        }

        [Fact]
        public async Task SubmitsAllDueJobsInOnePass()
        {
            using var cts = new CancellationTokenSource();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob(), MakeDueJob(), MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(3, invoker.SubmittedJobs.Count);
        }

        [Fact]
        public async Task SkipsCurrentlyRunningJob()
        {
            using var cts = new CancellationTokenSource();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeRunningJob()] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Empty(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task SkipsDisabledJob()
        {
            using var cts = new CancellationTokenSource();
            var dueJob = MakeDueJob();
            var disabledJob = new RecurringJob(Guid.NewGuid(), "TestJob", "Test job", "* * * * *", DateTimeOffset.UtcNow.AddDays(-2), null, null, enabled: false);
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [disabledJob, dueJob] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(dueJob.JobId, Assert.Single(invoker.SubmittedJobs).JobId);
        }

        [Fact]
        public async Task WithNoRecurringJobs_DoesNotCallSubmit()
        {
            using var cts = new CancellationTokenSource();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Empty(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task SubmitsDueJobsButNotRunningJobsFromMixedList()
        {
            using var cts = new CancellationTokenSource();
            var dueJobId = Guid.NewGuid();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob(dueJobId), MakeRunningJob()] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(repository, invoker).ExecuteAsync(cts.Token));

            var submitted = Assert.Single(invoker.SubmittedJobs);
            Assert.Equal(dueJobId, submitted.JobId);
        }

        [Fact]
        public async Task WithAlreadyCancelledToken_DoesNotGetRecurringJobs()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var getRecurringJobsCalled = false;
            var repository = new FakeJobStateRepository();
            repository.OnGetRecurringJobsCalled = () => getRecurringJobsCalled = true;
            var invoker = new CapturingRecurringJobInvoker();

            await BuildService(repository, invoker).ExecuteAsync(cts.Token);

            Assert.False(getRecurringJobsCalled);
        }

        [Fact]
        public async Task WhenReadingTheRecurringJobsFails_TriesAgainAndSubmitsTheDueJobOnce()
        {
            using var cts = new CancellationTokenSource();
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads <= 3) throw new InvalidOperationException("no database");
                cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(4, reads);
            Assert.Single(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenReadingFailsWithACancellationThatIsNotTheShutdown_TriesAgain()
        {
            using var cts = new CancellationTokenSource();
            var reads = 0;
            var repository = new FakeJobStateRepository();
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == 1) throw new TaskCanceledException("command timeout");
                cts.Cancel();
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, new CapturingRecurringJobInvoker()).ExecuteAsync(cts.Token));

            Assert.Equal(2, reads);
        }

        [Fact]
        public async Task WhenReadingFailsDuringShutdown_EndsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var reads = 0;
            var repository = new FakeJobStateRepository();
            repository.OnGetRecurringJobsCalled = () =>
            {
                reads++;
                cts.Cancel();
                throw new InvalidOperationException("no database");
            };
            var fakeLogger = new FakeLogger<RecurringJobSchedulerBackgroundService>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, new CapturingRecurringJobInvoker(), fakeLogger).ExecuteAsync(cts.Token));

            Assert.Equal(1, reads);
            Assert.Empty(fakeLogger.Messages);
        }

        [Fact]
        public async Task WhenSubmittingFailsDuringShutdown_EndsWithoutLoggingOrSubmittingFurtherJobs()
        {
            using var cts = new CancellationTokenSource();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob(), MakeDueJob()] };
            var invoker = new CapturingRecurringJobInvoker
            {
                OnSubmit = _ =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("no broker");
                }
            };
            var fakeLogger = new FakeLogger<RecurringJobSchedulerBackgroundService>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker, fakeLogger).ExecuteAsync(cts.Token));

            Assert.Single(invoker.SubmittedJobs);
            Assert.Empty(fakeLogger.Messages);
        }

        [Fact]
        public async Task DuringALongOutage_LogsOneExceptionSparseRemindersAndTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            const int readsInTwelveMinutes = 12 * 60 / 5;
            var reads = 0;
            var repository = new FakeJobStateRepository();
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads <= readsInTwelveMinutes) throw new InvalidOperationException("no database");
                cts.Cancel();
            };
            var fakeLogger = new FakeLogger<RecurringJobSchedulerBackgroundService>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, new CapturingRecurringJobInvoker(), fakeLogger).ExecuteAsync(cts.Token));

            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Warning, LogLevel.Information], fakeLogger.Messages.Select(message => message.Level));
            Assert.Single(fakeLogger.Messages, message => message.Exception is InvalidOperationException);
        }

        [Fact]
        public async Task WhenOneSubmissionFails_SubmitsTheOtherDueJobs()
        {
            using var cts = new CancellationTokenSource();
            var failingJobId = Guid.NewGuid();
            var otherJobId = Guid.NewGuid();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob(failingJobId), MakeDueJob(otherJobId)] };
            var submittedJobIds = new List<Guid>();
            var invoker = new CapturingRecurringJobInvoker
            {
                OnSubmit = recurringJob =>
                {
                    if (recurringJob.JobId == failingJobId) throw new InvalidOperationException("no broker");
                    submittedJobIds.Add(recurringJob.JobId);
                    cts.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal([otherJobId], submittedJobIds);
        }

        [Fact]
        public async Task WhenACronExpressionCannotBeParsed_SubmitsTheOtherDueJobs()
        {
            using var cts = new CancellationTokenSource();
            var dueJobId = Guid.NewGuid();
            var brokenJob = new RecurringJob(Guid.NewGuid(), "BrokenJob", "Broken job", "not a cron", DateTimeOffset.UtcNow.AddDays(-2), null, null);
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [brokenJob, MakeDueJob(dueJobId)] };
            var invoker = new CapturingRecurringJobInvoker { OnSubmit = _ => cts.Cancel() };
            var fakeLogger = new FakeLogger<RecurringJobSchedulerBackgroundService>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker, fakeLogger).ExecuteAsync(cts.Token));

            Assert.Equal(dueJobId, Assert.Single(invoker.SubmittedJobs).JobId);
            Assert.Contains("BrokenJob", Assert.Single(fakeLogger.Messages).Message);
        }

        [Fact]
        public async Task WhenTheStartIsNotRecorded_DoesNotSubmitTheRunAgainOnEveryCheck()
        {
            using var cts = new CancellationTokenSource();
            const int readsInOneMinute = 60 / 5;
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == readsInOneMinute) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Single(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenTheStartIsNotRecordedBeforeTheTriggerExpires_SubmitsTheRunAgain()
        {
            using var cts = new CancellationTokenSource();
            var readsUntilTheTriggerExpires = (int)(RecurringJob.TriggerExpiry / TimeSpan.FromSeconds(5)) + 2;
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == readsUntilTheTriggerExpires) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(2, invoker.SubmittedJobs.Count);
        }

        [Fact]
        public async Task WhenAnotherHostRecordsTheTriggerFirst_DoesNotSubmitTheRun()
        {
            using var cts = new CancellationTokenSource();
            var dueJob = MakeDueJob();
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [dueJob] };
            repository.OnGetRecurringJobsCalled = () => cts.Cancel();
            repository.OnTryRecordTriggerCalled = () => repository.RecurringJobsToReturn = [WithTrigger(dueJob, DateTimeOffset.UtcNow)];
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Empty(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenTwoSchedulersShareTheJobs_SubmitsEachRunOnce()
        {
            using var cts = new CancellationTokenSource();
            const int readsInOneMinute = 60 / 5;
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == 2 * readsInOneMinute) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(
                BuildScheduler(repository, invoker).ExecuteAsync(cts.Token),
                BuildScheduler(repository, invoker).ExecuteAsync(cts.Token)));

            Assert.Single(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenRecordingTheTriggerFails_DoesNotSubmitAndTriesAgainAtTheNextCheck()
        {
            using var cts = new CancellationTokenSource();
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            var recordings = 0;
            repository.OnTryRecordTriggerCalled = () =>
            {
                if (++recordings == 1) throw new InvalidOperationException("no database");
            };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == 3) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(2, recordings);
            Assert.Single(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenASubmissionFails_DoesNotRepeatItBeforeTheTriggerExpires()
        {
            using var cts = new CancellationTokenSource();
            const int readsInTwoMinutes = 2 * 60 / 5;
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == readsInTwoMinutes) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker { OnSubmit = _ => throw new InvalidOperationException("confirmation lost") };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Single(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenAFailedSubmissionReachedTheBroker_DoesNotSubmitTheRunAgainAndLogsTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            var dueJob = MakeDueJob();
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [dueJob] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == 2) repository.RecurringJobsToReturn = [WithTimes(dueJob, DateTimeOffset.UtcNow, null)];
                if (reads == 30) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker { OnSubmit = _ => throw new InvalidOperationException("confirmation lost") };
            var fakeLogger = new FakeLogger<RecurringJobSchedulerBackgroundService>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker, fakeLogger).ExecuteAsync(cts.Token));

            Assert.Single(invoker.SubmittedJobs);
            Assert.Equal([LogLevel.Error, LogLevel.Information], fakeLogger.Messages.Select(message => message.Level));
        }

        [Fact]
        public async Task AfterAFailedSubmissionWhoseRunIsRecorded_SubmitsTheNextRunRightAway()
        {
            using var cts = new CancellationTokenSource();
            var dueJob = MakeDueJob();
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [dueJob] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads != 2) return;
                repository.RecurringJobsToReturn = [WithTimes(dueJob, DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1))];
                cts.Cancel();
            };
            var submissions = 0;
            var invoker = new CapturingRecurringJobInvoker
            {
                OnSubmit = _ =>
                {
                    if (++submissions == 1) throw new InvalidOperationException("confirmation lost");
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(2, submissions);
        }

        [Fact]
        public async Task WhenTheDatabaseFailsAfterASubmission_DoesNotSubmitTheJobAgainRightAfterTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                reads++;
                if (reads is 2 or 3) throw new InvalidOperationException("no database");
                if (reads == 5) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Single(invoker.SubmittedJobs);
        }

        [Fact]
        public async Task WhenTheDatabaseFailsAfterASubmission_SubmitsTheJobAgainWhenItsStartIsStillNotRecordedAfterTheTriggerExpires()
        {
            using var cts = new CancellationTokenSource();
            var readsUntilTheTriggerExpires = (int)(RecurringJob.TriggerExpiry / TimeSpan.FromSeconds(5)) + 3;
            var reads = 0;
            var repository = new FakeJobStateRepository { RecurringJobsToReturn = [MakeDueJob()] };
            repository.OnGetRecurringJobsCalled = () =>
            {
                if (++reads == 2) throw new InvalidOperationException("no database");
                if (reads == readsUntilTheTriggerExpires) cts.Cancel();
            };
            var invoker = new CapturingRecurringJobInvoker();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildScheduler(repository, invoker).ExecuteAsync(cts.Token));

            Assert.Equal(2, invoker.SubmittedJobs.Count);
        }
    }

    private static RecurringJob MakeDueJob(Guid? jobId = null) =>
        new(jobId ?? Guid.NewGuid(), "TestJob", "Test job", "* * * * *",
            DateTimeOffset.UtcNow.AddDays(-2), null, null);

    private static RecurringJob MakeRunningJob() =>
        new(Guid.NewGuid(), "TestJob", "Test job", "* * * * *",
            DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddMinutes(-5), null);

    private static RecurringJob WithTimes(RecurringJob recurringJob, DateTimeOffset started, DateTimeOffset? completed) =>
        new(recurringJob.JobId, recurringJob.JobTypeName, recurringJob.Description, recurringJob.CronExpression, recurringJob.Created, started, completed);

    private static RecurringJob WithTrigger(RecurringJob recurringJob, DateTimeOffset triggered) =>
        new(recurringJob.JobId, recurringJob.JobTypeName, recurringJob.Description, recurringJob.CronExpression, recurringJob.Created, recurringJob.Started, recurringJob.Completed, triggered);

    private static TestableScheduler BuildScheduler(
        FakeJobStateRepository repository,
        CapturingRecurringJobInvoker invoker,
        ILogger<RecurringJobSchedulerBackgroundService>? logger = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IJobStateRepository>(repository);
        services.AddSingleton<IRecurringJobInvoker>(invoker);

        return new TestableScheduler(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new RecurringJobSchedulerBackgroundServiceOptions(TimeSpan.FromSeconds(5)),
            logger ?? NullLogger<RecurringJobSchedulerBackgroundService>.Instance)
        {
            TimeProvider = new VirtualTimeProvider()
        };
    }

    private static TestableScheduler BuildService(FakeJobStateRepository repository, CapturingRecurringJobInvoker invoker)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IJobStateRepository>(repository);
        services.AddSingleton<IRecurringJobInvoker>(invoker);
        var provider = services.BuildServiceProvider();

        return new TestableScheduler(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new RecurringJobSchedulerBackgroundServiceOptions(TimeSpan.FromDays(1)),
            NullLogger<RecurringJobSchedulerBackgroundService>.Instance);
    }

    private sealed class TestableScheduler(
        IServiceScopeFactory serviceScopeFactory,
        RecurringJobSchedulerBackgroundServiceOptions options,
        ILogger<RecurringJobSchedulerBackgroundService> logger)
        : RecurringJobSchedulerBackgroundService(serviceScopeFactory, options, logger)
    {
        public new Task ExecuteAsync(CancellationToken cancellationToken) => base.ExecuteAsync(cancellationToken);
    }

    private sealed class CapturingRecurringJobInvoker : IRecurringJobInvoker
    {
        public List<RecurringJob> SubmittedJobs { get; } = [];

        public Action<RecurringJob>? OnSubmit { get; init; }

        public Task Submit(RecurringJob recurringJob)
        {
            SubmittedJobs.Add(recurringJob);
            OnSubmit?.Invoke(recurringJob);
            return Task.CompletedTask;
        }
    }
}
