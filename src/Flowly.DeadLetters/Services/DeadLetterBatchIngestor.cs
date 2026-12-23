using System.Collections.Concurrent;
using Flowly.DeadLetters.Repositories;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Services;

internal class DeadLetterBatchIngestor(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<DeadLetterBatchIngestor> logger) : IDeadLetterBatchIngestor
{
    private readonly ConcurrentDictionary<BatchSourceKey, RepeatedFailureLog> _completeFailureLogs = new();
    private readonly ConcurrentDictionary<BatchSourceKey, RepeatedFailureLog> _persistFailureLogs = new();

    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public Task<bool> IngestForQueue(IDeadLetterReceiver receiver, IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string queueName, CancellationToken cancellationToken)
        => Ingest(receiver, messages, "queue", $"{providerName}/{queueName}", repository => repository.SaveBatch(messages, providerName, queueName, cancellationToken), cancellationToken);

    public Task<bool> IngestForEventSubscription(IDeadLetterReceiver receiver, IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string topicName, string subscriptionName, string displayName, CancellationToken cancellationToken)
        => Ingest(
            receiver,
            messages,
            "event subscription",
            $"{providerName}/{displayName}",
            repository => repository.SaveBatchForSubscription(messages, providerName, topicName, subscriptionName, cancellationToken),
            cancellationToken);

    private async Task<bool> Ingest(
        IDeadLetterReceiver receiver,
        IReadOnlyCollection<IDeadLetterMessage> messages,
        string sourceKind,
        string identifier,
        Func<IDeadLetterRepository, Task> saveBatch,
        CancellationToken cancellationToken)
    {
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IDeadLetterRepository>();
        var sourceKey = new BatchSourceKey(sourceKind, identifier);

        try
        {
            await saveBatch(repository);

            if (_persistFailureLogs.TryGetValue(sourceKey, out var persistFailureLog))
                persistFailureLog.Succeeded();
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();

            GetOrAddPersistFailureLog(sourceKey).Failed(ex);

            foreach (var message in messages)
            {
                await receiver.AbandonMessage(message, cancellationToken);
            }

            return false;
        }

        var completedCount = 0;

        try
        {
            foreach (var message in messages)
            {
                await receiver.CompleteMessage(message, cancellationToken);
                completedCount++;
            }

            if (_completeFailureLogs.TryGetValue(sourceKey, out var completeFailureLog))
                completeFailureLog.Succeeded();

            logger.LogInformation("Dead letter ingestion persisted {Count} messages from {SourceKind} '{Identifier}'", messages.Count, sourceKind, identifier);

            return true;
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();

            GetOrAddCompleteFailureLog(sourceKey).Failed(ex);

            foreach (var message in messages.Skip(completedCount))
            {
                await receiver.AbandonMessage(message, cancellationToken);
            }

            return false;
        }
    }

    private RepeatedFailureLog GetOrAddPersistFailureLog(BatchSourceKey sourceKey)
        => _persistFailureLogs.GetOrAdd(
            sourceKey,
            key => new RepeatedFailureLog(logger, TimeProvider, $"Persisting dead letters from {key.SourceKind} '{key.Identifier}'"));

    private RepeatedFailureLog GetOrAddCompleteFailureLog(BatchSourceKey sourceKey)
        => _completeFailureLogs.GetOrAdd(
            sourceKey,
            key => new RepeatedFailureLog(logger, TimeProvider, $"Completing dead letters from {key.SourceKind} '{key.Identifier}'"));

    private readonly record struct BatchSourceKey(string SourceKind, string Identifier);
}
