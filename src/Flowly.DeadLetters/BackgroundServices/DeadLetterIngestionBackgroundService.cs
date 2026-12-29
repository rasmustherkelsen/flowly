using Flowly.DeadLetters.Services;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.BackgroundServices;

internal class DeadLetterIngestionBackgroundService(
    IMessageBusClientRegistry clientRegistry,
    DeadLetterIngestionSettings settings,
    IDeadLetterBatchIngestor batchIngestor,
    ILogger<DeadLetterIngestionBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    internal DeadLetterIngestionSettings Settings => settings;

    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    private RepeatedFailureLog FailureLog => field ??= new RepeatedFailureLog(
        logger,
        TimeProvider,
        $"Dead letter ingestion for queue '{settings.QueueName}' on provider '{settings.ProviderName}'");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Dead letter ingestion started for queue '{QueueName}' on provider '{ProviderName}'", settings.QueueName, settings.ProviderName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var client = clientRegistry.GetClient(settings.ProviderName);
                await using var receiver = await client.CreateDeadLetterReceiver(settings.QueueName);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var messages = await receiver.ReceiveMessages(50, PollInterval, stoppingToken);
                    var ingested = messages.Count == 0 || await batchIngestor.IngestForQueue(receiver, messages, settings.ProviderName, settings.QueueName, stoppingToken);

                    FailureLog.Succeeded();

                    if (!ingested)
                        await Task.Delay(RetryDelay, TimeProvider, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (stoppingToken.IsCancellationRequested)
                    break;

                FailureLog.Failed(ex);

                try
                {
                    await Task.Delay(RetryDelay, TimeProvider, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}
