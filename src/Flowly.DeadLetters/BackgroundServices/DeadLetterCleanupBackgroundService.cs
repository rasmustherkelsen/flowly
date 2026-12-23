using System.Diagnostics;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Telemetry;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flowly.DeadLetters.BackgroundServices;

internal class DeadLetterCleanupBackgroundService(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<DeadLetterTrackingOptions> options,
    IDeadLetterCleanupInstrumentation cleanupInstrumentation,
    IDeadLetterOperationInstrumentation operationInstrumentation,
    ILogger<DeadLetterCleanupBackgroundService> logger) : BackgroundService
{
    private const int PurgeBatchSize = 500;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(1);

    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    private RepeatedFailureLog CleanupFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Dead letter cleanup");

    private RepeatedFailureLog RequeuedPurgeFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Dead letter cleanup: deleting requeued dead letters");

    private RepeatedFailureLog PendingPurgeFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Dead letter cleanup: deleting expired pending dead letters");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CleanupInterval, TimeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!IsCleanupConfigured())
                continue;

            await Try(RunScheduledCleanup, CleanupFailureLog, stoppingToken);
        }
    }

    private async Task RunScheduledCleanup(CancellationToken stoppingToken)
    {
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        await RunCleanup(scope.ServiceProvider.GetRequiredService<IDeadLetterRepository>(), stoppingToken);

        CleanupFailureLog.Succeeded();
    }

    private bool IsCleanupConfigured()
    {
        var opts = options.Value;

        return opts.DeleteRequeuedMessagesAfter.HasValue || opts.DeleteDeadLetteredMessagesAfter.HasValue;
    }

    internal async Task RunCleanup(IDeadLetterRepository repository, CancellationToken stoppingToken)
    {
        var opts = options.Value;

        if (opts.DeleteRequeuedMessagesAfter is { } deleteRequeuedMessagesAfter)
            await Try(cancellationToken => PurgeRequeued(repository, deleteRequeuedMessagesAfter, cancellationToken), RequeuedPurgeFailureLog, stoppingToken);

        if (opts.DeleteDeadLetteredMessagesAfter is { } deleteDeadLetteredMessagesAfter)
            await Try(cancellationToken => PurgeExpiredPending(repository, deleteDeadLetteredMessagesAfter, cancellationToken), PendingPurgeFailureLog, stoppingToken);
    }

    private async Task PurgeRequeued(IDeadLetterRepository repository, TimeSpan age, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var requeuedDeleted = await repository.DeleteRequeuedOlderThan(age, cancellationToken);

        if (requeuedDeleted > 0)
            cleanupInstrumentation.RecordRequeuedPurged(requeuedDeleted);

        RequeuedPurgeFailureLog.Succeeded();
    }

    private async Task PurgeExpiredPending(IDeadLetterRepository repository, TimeSpan age, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var totalPurged = 0;

        try
        {
            while (true)
            {
                var pendingPurged = await repository.DeletePendingOlderThan(age, PurgeBatchSize, cancellationToken);

                if (pendingPurged.Count == 0)
                    break;

                totalPurged += pendingPurged.Count;

                foreach (var deadLetter in pendingPurged)
                {
                    try
                    {
                        RecordExpiredDiscard(deadLetter);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to record expired-discard telemetry for dead letter {MessageId}", deadLetter.MessageId);
                    }
                }
            }
        }
        finally
        {
            if (totalPurged > 0)
                cleanupInstrumentation.RecordPendingPurged(totalPurged);
        }

        PendingPurgeFailureLog.Succeeded();
    }

    private void RecordExpiredDiscard(PurgedDeadLetter deadLetter)
    {
        var current = Activity.Current;

        try
        {
            var originalContext = DeadLetterPropertiesConverter.ParseActivityContext(deadLetter.MessageProperties);
            using var activity = operationInstrumentation.StartDiscard(deadLetter.QueueName, deadLetter.MessageId, originalContext);

            activity.MarkSucceeded();
            operationInstrumentation.RecordDiscarded(deadLetter.QueueName, DeadLetterDiscardReason.Expired);
        }
        finally
        {
            Activity.Current = current;
        }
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
