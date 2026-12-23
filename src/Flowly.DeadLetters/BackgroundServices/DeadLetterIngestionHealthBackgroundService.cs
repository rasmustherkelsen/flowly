using Flowly.DeadLetters.Services;
using Flowly.MessageInfrastructure.BackgroundServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.BackgroundServices;

internal class DeadLetterIngestionHealthBackgroundService(
    DeadLetterIngestionHealthSettings healthSettings,
    IDeadLetterIngestionHealthChecker healthChecker,
    ILogger<DeadLetterIngestionHealthBackgroundService> logger) : BackgroundService
{
    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    private RepeatedFailureLog HealthCheckFailureLog => field ??= new RepeatedFailureLog(logger, TimeProvider, "Dead letter ingestion health check");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(healthSettings.CheckInterval, TimeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await healthChecker.CheckAll(stoppingToken);

                HealthCheckFailureLog.Succeeded();
            }
            catch (Exception exception)
            {
                stoppingToken.ThrowIfCancellationRequested();

                HealthCheckFailureLog.Failed(exception);
            }
        }
    }
}
