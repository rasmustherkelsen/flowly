using System.Reflection;
using Flowly.Jobs.BackgroundServices;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Tests.Fakes;
using Flowly.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flowly.Jobs.Tests.BackgroundServices;

public class JobMaintenanceBackgroundServiceTests
{
    public class PerformMaintenance
    {
        [Fact]
        public async Task AlwaysFailsJobsWithoutSignOfLifeForThirtyMinutes()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions());

            await service.PerformMaintenance(repository);

            var threshold = Assert.Single(repository.HungJobThresholds);
            Assert.Equal(TimeSpan.FromMinutes(30), threshold);
        }

        [Fact]
        public async Task AlwaysFailsJobsNotStartedBeforeTheirDeadline()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions());

            await service.PerformMaintenance(repository);

            Assert.Equal(1, repository.JobsNotStartedBeforeDeadlineFailedCount);
        }

        [Fact]
        public async Task AlwaysRemovesAliveStatusesOfMissingJobsWithoutSignOfLifeForThirtyMinutes()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions());

            await service.PerformMaintenance(repository);

            var age = Assert.Single(repository.OrphanedJobAliveStatusesRemovedOlderThan);
            Assert.Equal(TimeSpan.FromMinutes(30), age);
        }

        [Fact]
        public async Task WhenDeleteCompletedJobsAfterIsSet_RemovesCompletedJobsOlderThanSpecifiedAge()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions { DeleteCompletedJobsAfter = TimeSpan.FromDays(30) });

            await service.PerformMaintenance(repository);

            var age = Assert.Single(repository.CompletedJobsRemovedOlderThan);
            Assert.Equal(TimeSpan.FromDays(30), age);
        }

        [Fact]
        public async Task WhenDeleteCompletedJobsAfterIsNull_DoesNotRemoveCompletedJobs()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions { DeleteCompletedJobsAfter = null });

            await service.PerformMaintenance(repository);

            Assert.Empty(repository.CompletedJobsRemovedOlderThan);
        }

        [Fact]
        public async Task WhenDeleteFailedJobsAfterIsSet_RemovesFailedJobsOlderThanSpecifiedAge()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions { DeleteFailedJobsAfter = TimeSpan.FromDays(7) });

            await service.PerformMaintenance(repository);

            var age = Assert.Single(repository.FailedJobsRemovedOlderThan);
            Assert.Equal(TimeSpan.FromDays(7), age);
        }

        [Fact]
        public async Task WhenDeleteFailedJobsAfterIsNull_DoesNotRemoveFailedJobs()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions { DeleteFailedJobsAfter = null });

            await service.PerformMaintenance(repository);

            Assert.Empty(repository.FailedJobsRemovedOlderThan);
        }

        [Fact]
        public async Task WithAllOptionsSet_CallsAllMethods()
        {
            var repository = new FakeJobStateRepository();
            var service = BuildService(new JobStateTrackingOptions
            {
                DeleteCompletedJobsAfter = TimeSpan.FromDays(30),
                DeleteFailedJobsAfter = TimeSpan.FromDays(7)
            });

            await service.PerformMaintenance(repository);

            Assert.Single(repository.HungJobThresholds);
            Assert.Single(repository.CompletedJobsRemovedOlderThan);
            Assert.Single(repository.FailedJobsRemovedOlderThan);
            Assert.Single(repository.OrphanedJobAliveStatusesRemovedOlderThan);
        }

        [Theory]
        [InlineData(HungJobsStep)]
        [InlineData(NotStartedJobsStep)]
        [InlineData(nameof(IJobStateRepository.FailOverranRecurringJobs))]
        [InlineData(nameof(IJobStateRepository.FailMissedRecurringJobs))]
        [InlineData(nameof(IJobStateRepository.RemoveCompletedJobsOlderThan))]
        [InlineData(nameof(IJobStateRepository.RemoveFailedJobsOlderThan))]
        [InlineData(nameof(IJobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan))]
        public async Task WhenOneStepFails_TriesTheOtherSteps(string failingStep)
        {
            var (repository, calls) = ScriptedRepository.Create(step =>
            {
                if (step == failingStep) throw new InvalidOperationException("no database");
            });

            await BuildService(AllSteps).PerformMaintenance(repository);

            Assert.Equal(
                [
                    HungJobsStep,
                    NotStartedJobsStep,
                    nameof(IJobStateRepository.FailOverranRecurringJobs),
                    nameof(IJobStateRepository.FailMissedRecurringJobs),
                    nameof(IJobStateRepository.RemoveCompletedJobsOlderThan),
                    nameof(IJobStateRepository.RemoveFailedJobsOlderThan),
                    nameof(IJobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan)
                ],
                calls);
        }

        [Fact]
        public async Task WhenOneStepFails_LogsThatStepOnly()
        {
            var (repository, _) = ScriptedRepository.Create(step =>
            {
                if (step == nameof(IJobStateRepository.RemoveCompletedJobsOlderThan)) throw new InvalidOperationException("no database");
            });
            var fakeLogger = new FakeLogger<JobMaintenanceBackgroundService>();

            await BuildService(AllSteps, fakeLogger).PerformMaintenance(repository);

            var message = Assert.Single(fakeLogger.Messages);
            Assert.Equal(LogLevel.Error, message.Level);
            Assert.IsType<InvalidOperationException>(message.Exception);
            Assert.Contains("deleting completed jobs", message.Message);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailingStep_SkipsTheOtherStepsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var (repository, calls) = ScriptedRepository.Create(_ =>
            {
                cts.Cancel();
                throw new InvalidOperationException("no database");
            });
            var fakeLogger = new FakeLogger<JobMaintenanceBackgroundService>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(AllSteps, fakeLogger).PerformMaintenance(repository, cts.Token));

            Assert.Equal([HungJobsStep], calls);
            Assert.Empty(fakeLogger.Messages);
        }
    }

    public class ExecuteAsync
    {
        [Fact]
        public async Task WhenARunFails_RunsAgainOnTheNextTickAndLogsTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var runs = 0;
            var (repository, _) = ScriptedRepository.Create(step =>
            {
                if (step != HungJobsStep) return;

                virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

                if (++runs <= 2) throw new InvalidOperationException("no database");
                if (runs == 4) cts.Cancel();
            });
            var fakeLogger = new FakeLogger<JobMaintenanceBackgroundService>();

            await Run(BuildMaintenance(repository, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal(4, runs);
            Assert.Equal([LogLevel.Error, LogLevel.Information], fakeLogger.Messages.Select(message => message.Level));
        }

        [Fact]
        public async Task WhenTheRepositoryCannotBeResolved_RunsAgainOnTheNextTick()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var resolutions = 0;
            var services = new ServiceCollection();
            services.AddScoped<IJobStateRepository>(_ =>
            {
                virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

                if (++resolutions == 1) throw new InvalidOperationException("no repository");
                cts.Cancel();

                return new FakeJobStateRepository();
            });
            var fakeLogger = new FakeLogger<JobMaintenanceBackgroundService>();

            await Run(BuildMaintenance(services, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal(2, resolutions);
            Assert.IsType<InvalidOperationException>(Assert.Single(fakeLogger.Messages).Exception);
        }

        [Fact]
        public async Task DuringALongOutage_LogsOneExceptionPerStepAndSparseReminders()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var runs = 0;
            var (repository, _) = ScriptedRepository.Create(step =>
            {
                if (step == HungJobsStep)
                {
                    virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
                    runs++;
                }

                if (step == nameof(IJobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan) && runs == 11)
                    cts.Cancel();

                throw new InvalidOperationException("no database");
            });
            var fakeLogger = new FakeLogger<JobMaintenanceBackgroundService>();

            await Run(BuildMaintenance(repository, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal(7, fakeLogger.Messages.Count(message => message.Exception is InvalidOperationException));
            Assert.Equal(13, fakeLogger.Messages.Count(message => message.Level == LogLevel.Warning));
            Assert.Equal(20, fakeLogger.Messages.Count);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailingStep_EndsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var (repository, calls) = ScriptedRepository.Create(_ =>
            {
                cts.Cancel();
                throw new InvalidOperationException("no database");
            });
            var fakeLogger = new FakeLogger<JobMaintenanceBackgroundService>();

            await Run(BuildMaintenance(repository, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal([HungJobsStep], calls);
            Assert.Empty(fakeLogger.Messages);
        }

        private static async Task Run(TestableMaintenance testableMaintenance, VirtualTimeProvider virtualTimeProvider, CancellationToken cancellationToken)
        {
            var execution = testableMaintenance.ExecuteAsync(cancellationToken);
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        }

        private static TestableMaintenance BuildMaintenance(IJobStateRepository repository, ILogger<JobMaintenanceBackgroundService> logger, VirtualTimeProvider virtualTimeProvider)
            => BuildMaintenance(new ServiceCollection().AddSingleton(repository), logger, virtualTimeProvider);

        private static TestableMaintenance BuildMaintenance(IServiceCollection services, ILogger<JobMaintenanceBackgroundService> logger, VirtualTimeProvider virtualTimeProvider)
            => new(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Options.Create(AllSteps), logger) { TimeProvider = virtualTimeProvider };
    }

    private const string HungJobsStep = "HungJobs";

    private const string NotStartedJobsStep = nameof(IJobStateRepository.FailJobsNotStartedBeforeDeadline);

    private static readonly JobStateTrackingOptions AllSteps = new()
    {
        DeleteCompletedJobsAfter = TimeSpan.FromDays(30),
        DeleteFailedJobsAfter = TimeSpan.FromDays(7)
    };

    private static JobMaintenanceBackgroundService BuildService(JobStateTrackingOptions opts, ILogger<JobMaintenanceBackgroundService>? logger = null)
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        return new JobMaintenanceBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(opts),
            logger ?? NullLogger<JobMaintenanceBackgroundService>.Instance);
    }

    private sealed class TestableMaintenance(
        IServiceScopeFactory serviceScopeFactory,
        IOptions<JobStateTrackingOptions> options,
        ILogger<JobMaintenanceBackgroundService> logger)
        : JobMaintenanceBackgroundService(serviceScopeFactory, options, logger)
    {
        public new Task ExecuteAsync(CancellationToken cancellationToken) => base.ExecuteAsync(cancellationToken);
    }

    private class ScriptedRepository : DispatchProxy
    {
        private readonly List<string> _calls = [];
        private Action<string> _onStep = _ => { };

        public static (IJobStateRepository Repository, IReadOnlyList<string> Calls) Create(Action<string> onStep)
        {
            var repository = Create<IJobStateRepository, ScriptedRepository>();
            var scriptedRepository = (ScriptedRepository)repository;
            scriptedRepository._onStep = onStep;

            return (repository, scriptedRepository._calls);
        }

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var step = targetMethod!.Name == nameof(IJobStateRepository.FailHungJobs) ? HungJobsStep : targetMethod.Name;
            _calls.Add(step);
            _onStep(step);

            return Task.CompletedTask;
        }
    }
}
