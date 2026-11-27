using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Senders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.BackgroundServices;

internal class RecurringJobSchedulerBackgroundService(
    IServiceScopeFactory serviceScopeFactory,
    RecurringJobSchedulerBackgroundServiceOptions recurringJobSchedulerBackgroundServiceOptions,
    ILogger<RecurringJobSchedulerBackgroundService> logger) : BackgroundService
{
    private readonly Dictionary<Guid, RepeatedFailureLog> _submissionFailureLogs = new();
    private bool _databaseFailed;

    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    private RepeatedFailureLog DatabaseFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Reading the recurring jobs from the job database");

    private RecurringJobSubmissionHold SubmissionHold => field ??= new RecurringJobSubmissionHold(TimeProvider);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var jobStateRepository = scope.ServiceProvider.GetRequiredService<IJobStateRepository>();

        var recurringJobInvoker = scope.ServiceProvider.GetRequiredService<IRecurringJobInvoker>();

        while (stoppingToken.IsCancellationRequested == false)
        {
            foreach (var recurringJob in await ReadRecurringJobs(jobStateRepository, stoppingToken))
            {
                await SubmitWhenDue(recurringJob, recurringJobInvoker, stoppingToken);
            }

            await Task.Delay(recurringJobSchedulerBackgroundServiceOptions.DelayBetweenChecks, TimeProvider, stoppingToken);
        }
    }

    private async Task<IReadOnlyCollection<RecurringJob>> ReadRecurringJobs(IJobStateRepository jobStateRepository, CancellationToken stoppingToken)
    {
        try
        {
            var recurringJobs = await jobStateRepository.GetRecurringJobs();

            DatabaseFailureLog.Succeeded();

            if (_databaseFailed)
                SubmissionHold.DatabaseRecovered();

            _databaseFailed = false;

            return recurringJobs;
        }
        catch (Exception exception)
        {
            stoppingToken.ThrowIfCancellationRequested();

            _databaseFailed = true;
            DatabaseFailureLog.Failed(exception);

            return [];
        }
    }

    private async Task SubmitWhenDue(RecurringJob recurringJob, IRecurringJobInvoker recurringJobInvoker, CancellationToken stoppingToken)
    {
        try
        {
            if (recurringJob.IsDue())
            {
                if (SubmissionHold.IsHeld(recurringJob))
                    return;

                await Submit(recurringJob, recurringJobInvoker);
            }

            if (_submissionFailureLogs.TryGetValue(recurringJob.JobId, out var submissionFailureLog))
                submissionFailureLog.Succeeded();
        }
        catch (Exception exception)
        {
            stoppingToken.ThrowIfCancellationRequested();

            GetOrAddSubmissionFailureLog(recurringJob).Failed(exception);
        }
    }

    private async Task Submit(RecurringJob recurringJob, IRecurringJobInvoker recurringJobInvoker)
    {
        try
        {
            SubmissionHold.Submitting(recurringJob);
            await recurringJobInvoker.Submit(recurringJob);
        }
        catch
        {
            SubmissionHold.SubmissionFailed(recurringJob);
            throw;
        }
    }

    private RepeatedFailureLog GetOrAddSubmissionFailureLog(RecurringJob recurringJob)
    {
        if (!_submissionFailureLogs.TryGetValue(recurringJob.JobId, out var submissionFailureLog))
            _submissionFailureLogs[recurringJob.JobId] = submissionFailureLog = new RepeatedFailureLog(logger, TimeProvider, $"Submitting recurring job '{recurringJob.JobTypeName}'");

        return submissionFailureLog;
    }
}
