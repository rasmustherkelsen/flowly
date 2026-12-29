using Flowly.Jobs.Repositories;
using Flowly.MessageInfrastructure.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flowly.Jobs.BackgroundServices;

internal class JobMaintenanceBackgroundService(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<JobStateTrackingOptions> options,
    ILogger<JobMaintenanceBackgroundService> logger) : BackgroundService
{
    internal static readonly TimeSpan HungJobThreshold = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    private RepeatedFailureLog MaintenanceFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance");

    private RepeatedFailureLog HungJobsFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: failing hung jobs");

    private RepeatedFailureLog JobsNotStartedFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: failing jobs not started before their start deadline");

    private RepeatedFailureLog OverranRecurringJobsFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: failing scheduled runs that exceeded their maximum run duration");

    private RepeatedFailureLog MissedRecurringJobsFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: failing scheduled runs that did not start");

    private RepeatedFailureLog CompletedJobsFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: deleting completed jobs");

    private RepeatedFailureLog FailedJobsFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: deleting failed jobs");

    private RepeatedFailureLog OrphanedAliveStatusesFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Job maintenance: deleting alive statuses of jobs that do not exist");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, TimeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await Try(RunMaintenance, MaintenanceFailureLog, stoppingToken);
        }
    }

    private async Task RunMaintenance(CancellationToken stoppingToken)
    {
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        await PerformMaintenance(scope.ServiceProvider.GetRequiredService<IJobStateRepository>(), stoppingToken);

        MaintenanceFailureLog.Succeeded();
    }

    internal async Task PerformMaintenance(IJobStateRepository repository, CancellationToken stoppingToken = default)
    {
        await Try(cancellationToken => FailHungJobs(repository, cancellationToken), HungJobsFailureLog, stoppingToken);
        await Try(cancellationToken => FailJobsNotStartedBeforeDeadline(repository, cancellationToken), JobsNotStartedFailureLog, stoppingToken);
        await Try(cancellationToken => FailOverranRecurringJobs(repository, cancellationToken), OverranRecurringJobsFailureLog, stoppingToken);
        await Try(cancellationToken => FailMissedRecurringJobs(repository, cancellationToken), MissedRecurringJobsFailureLog, stoppingToken);
        await Try(cancellationToken => DeleteCompletedJobs(repository, cancellationToken), CompletedJobsFailureLog, stoppingToken);
        await Try(cancellationToken => DeleteFailedJobs(repository, cancellationToken), FailedJobsFailureLog, stoppingToken);
        await Try(cancellationToken => DeleteOrphanedAliveStatuses(repository, cancellationToken), OrphanedAliveStatusesFailureLog, stoppingToken);
    }

    private async Task FailHungJobs(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await repository.FailHungJobs(HungJobThreshold);

        HungJobsFailureLog.Succeeded();
    }

    private async Task FailJobsNotStartedBeforeDeadline(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await repository.FailJobsNotStartedBeforeDeadline();

        JobsNotStartedFailureLog.Succeeded();
    }

    private async Task FailOverranRecurringJobs(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await repository.FailOverranRecurringJobs(TimeProvider.GetUtcNow(), cancellationToken);

        OverranRecurringJobsFailureLog.Succeeded();
    }

    private async Task FailMissedRecurringJobs(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await repository.FailMissedRecurringJobs(TimeProvider.GetUtcNow(), cancellationToken);

        MissedRecurringJobsFailureLog.Succeeded();
    }

    private async Task DeleteCompletedJobs(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (options.Value.DeleteCompletedJobsAfter is { } deleteCompletedJobsAfter)
            await repository.RemoveCompletedJobsOlderThan(deleteCompletedJobsAfter);

        CompletedJobsFailureLog.Succeeded();
    }

    private async Task DeleteFailedJobs(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (options.Value.DeleteFailedJobsAfter is { } deleteFailedJobsAfter)
            await repository.RemoveFailedJobsOlderThan(deleteFailedJobsAfter);

        FailedJobsFailureLog.Succeeded();
    }

    private async Task DeleteOrphanedAliveStatuses(IJobStateRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await repository.RemoveOrphanedJobAliveStatusesOlderThan(HungJobThreshold);

        OrphanedAliveStatusesFailureLog.Succeeded();
    }

    private static async Task Try(Func<CancellationToken, Task> action, RepeatedFailureLog failureLog, CancellationToken stoppingToken)
    {
        try
        {
            await action(stoppingToken);
        }
        catch (Exception exception)
        {
            stoppingToken.ThrowIfCancellationRequested();

            failureLog.Failed(exception);
        }
    }
}
