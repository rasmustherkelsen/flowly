using System.Text.Json;
using Flowly.DeadLetters.DatabaseModel;
using Flowly.DeadLetters.Telemetry;
using Flowly.Transport;
using Microsoft.EntityFrameworkCore;

namespace Flowly.DeadLetters.Repositories;

internal class DeadLetterRepository(IDbContextFactory<DeadLetterDataContext> contextFactory, IDeadLetterEvents deadLetterEvents) : IDeadLetterRepository
{
    public async Task SaveBatch(IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string queueName, CancellationToken cancellationToken = default)
    {
        await PersistBatch(messages, providerName, queueName, null, cancellationToken);
    }

    public async Task SaveBatchForSubscription(IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string topicName, string subscriptionName, CancellationToken cancellationToken = default)
    {
        await PersistBatch(messages, providerName, topicName, subscriptionName, cancellationToken);
    }

    public async Task<DateTimeOffset?> GetLastIngestionTime(string providerName, string queueName, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.DeadLetters
            .Where(d => d.QueueName == queueName && d.SubscriptionName == null && (d.ProviderName == providerName || d.ProviderName == null))
            .MaxAsync(d => (DateTimeOffset?)d.DeadLetteredAt, cancellationToken);
    }

    public async Task<DateTimeOffset?> GetLastIngestionTimeForSubscription(string providerName, string topicName, string subscriptionName, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.DeadLetters
            .Where(d => d.QueueName == topicName && d.SubscriptionName == subscriptionName && (d.ProviderName == providerName || d.ProviderName == null))
            .MaxAsync(d => (DateTimeOffset?)d.DeadLetteredAt, cancellationToken);
    }

    public async Task<int> BackfillProviderName(string providerName, string queueName, string? subscriptionName, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var lowerQueueName = queueName.ToLower();
        var lowerSubscriptionName = subscriptionName?.ToLower();

        return await context.DeadLetters
            .Where(d => d.ProviderName == null
                        && d.QueueName.ToLower() == lowerQueueName
                        && (lowerSubscriptionName == null ? d.SubscriptionName == null : d.SubscriptionName != null && d.SubscriptionName.ToLower() == lowerSubscriptionName))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.ProviderName, providerName), cancellationToken);
    }

    public async Task<IReadOnlyCollection<IDeadLetter>> GetAll(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.DeadLetters
            .AsNoTracking()
            .OrderByDescending(d => d.DeadLetteredAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<DeadLetterPage> Query(DeadLetterQuery deadLetterQuery, CancellationToken cancellationToken = default)
    {
        var items = ReadPage(deadLetterQuery, cancellationToken);
        var totalCount = deadLetterQuery.IncludeTotalCount ? CountMatching(deadLetterQuery, cancellationToken) : Task.FromResult<int?>(null);

        await Task.WhenAll(items, totalCount);

        return new DeadLetterPage(await items, await totalCount);
    }

    public async Task<IDeadLetter?> Get(string messageId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.DeadLetters
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.MessageId == messageId, cancellationToken);
    }

    public async Task<bool> MarkAsRequeued(string messageId, string? requeuedBy, string? replacementMessageBody = null, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var updatedCount = await context.DeadLetters
            .Where(d => d.MessageId == messageId && d.Status == DeadLetterStatus.Pending)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.Status, DeadLetterStatus.Requeued)
                    .SetProperty(d => d.RequeuedAt, DateTimeOffset.UtcNow)
                    .SetProperty(d => d.RequeuedBy, requeuedBy)
                    .SetProperty(d => d.ReplacementMessageBody, replacementMessageBody),
                cancellationToken);

        return updatedCount > 0;
    }

    public async Task RevertRequeued(string messageId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        await context.DeadLetters
            .Where(d => d.MessageId == messageId && d.Status == DeadLetterStatus.Requeued)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.Status, DeadLetterStatus.Pending)
                    .SetProperty(d => d.RequeuedAt, (DateTimeOffset?)null)
                    .SetProperty(d => d.RequeuedBy, (string?)null)
                    .SetProperty(d => d.ReplacementMessageBody, (string?)null),
                cancellationToken);
    }

    public async Task<bool> DeletePending(string messageId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var deletedCount = await context.DeadLetters
            .Where(d => d.MessageId == messageId && d.Status == DeadLetterStatus.Pending)
            .ExecuteDeleteAsync(cancellationToken);

        return deletedCount > 0;
    }

    public async Task<ResolvedDeadLetter?> DeleteResolvedRequeued(string messageId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var deadLetter = await context.DeadLetters
            .AsNoTracking()
            .Where(d => d.MessageId == messageId)
            .Select(d => new ResolvedDeadLetter(d.MessageId, d.ProviderName, d.QueueName, d.SubscriptionName, d.RequeuedBy))
            .FirstOrDefaultAsync(cancellationToken);

        if (deadLetter is null)
            return null;

        var deletedCount = await context.DeadLetters
            .Where(d => d.MessageId == messageId)
            .ExecuteDeleteAsync(cancellationToken);

        return deletedCount > 0 ? deadLetter : null;
    }

    public async Task<int> DeleteRequeuedOlderThan(TimeSpan age, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var cutOff = DateTimeOffset.UtcNow - age;

        return await context.DeadLetters
            .Where(d => d.Status == DeadLetterStatus.Requeued && d.RequeuedAt < cutOff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<PurgedDeadLetter>> DeletePendingOlderThan(TimeSpan age, int batchSize, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var cutOff = DateTimeOffset.UtcNow - age;

        var candidates = await context.DeadLetters
            .AsNoTracking()
            .Where(d => d.Status == DeadLetterStatus.Pending && d.DeadLetteredAt < cutOff)
            .Take(batchSize)
            .Select(d => new PurgedDeadLetter(d.MessageId, d.QueueName, d.MessageProperties))
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
            return candidates;

        return await DeletePendingBatch(context, candidates, cutOff, cancellationToken);
    }

    private async Task<IReadOnlyList<IDeadLetter>> ReadPage(DeadLetterQuery deadLetterQuery, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var ordered = Filter(context.DeadLetters.AsNoTracking(), deadLetterQuery)
            .OrderByDescending(d => d.DeadLetteredAt)
            .ThenBy(d => d.MessageId);

        var skipped = deadLetterQuery.Skip > 0 ? ordered.Skip(deadLetterQuery.Skip) : ordered;
        return await skipped.Take(deadLetterQuery.EffectiveTake).ToListAsync(cancellationToken);
    }

    private async Task<int?> CountMatching(DeadLetterQuery deadLetterQuery, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await Filter(context.DeadLetters.AsNoTracking(), deadLetterQuery).CountAsync(cancellationToken);
    }

    private static IQueryable<DeadLetter> Filter(IQueryable<DeadLetter> deadLetters, DeadLetterQuery deadLetterQuery)
    {
        if (deadLetterQuery.ProviderName is { } providerName)
        {
            var lowerProviderName = providerName.ToLower();
            deadLetters = deadLetters.Where(d => d.ProviderName != null && d.ProviderName.ToLower() == lowerProviderName);
        }

        if (deadLetterQuery.QueueName is { } queueName)
        {
            deadLetters = deadLetters.Where(d => d.QueueName == queueName);
        }

        if (deadLetterQuery.SubscriptionName is { } subscriptionName)
        {
            deadLetters = deadLetters.Where(d => d.SubscriptionName == subscriptionName);
        }

        if (deadLetterQuery.Status is { } status)
        {
            deadLetters = deadLetters.Where(d => d.Status == status);
        }

        if (deadLetterQuery.MessageId is { } messageId)
        {
            deadLetters = deadLetters.Where(d => d.MessageId == messageId);
        }

        return deadLetters;
    }

    private static async Task<IReadOnlyCollection<PurgedDeadLetter>> DeletePendingBatch(DeadLetterDataContext context, IReadOnlyList<PurgedDeadLetter> batch, DateTimeOffset cutOff, CancellationToken cancellationToken)
    {
        var batchIds = batch.Select(d => d.MessageId).ToHashSet();

        var deletedCount = await context.DeadLetters
            .Where(d => batchIds.Contains(d.MessageId) && d.Status == DeadLetterStatus.Pending && d.DeadLetteredAt < cutOff)
            .ExecuteDeleteAsync(cancellationToken);

        if (deletedCount == batch.Count)
            return batch;

        var survivingIds = await context.DeadLetters
            .Where(d => batchIds.Contains(d.MessageId))
            .Select(d => d.MessageId)
            .ToHashSetAsync(cancellationToken);

        return batch.Where(d => !survivingIds.Contains(d.MessageId)).ToList();
    }

    private async Task PersistBatch(IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string queueName, string? subscriptionName, CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
        {
            return;
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var uniqueMessages = new List<(string MessageId, IDeadLetterMessage Message)>(messages.Count);
        var incomingIds = new HashSet<string>(messages.Count);

        foreach (var message in messages)
        {
            var messageId = ResolveMessageId(message.MessageId);
            if (incomingIds.Add(messageId))
            {
                uniqueMessages.Add((messageId, message));
            }
        }

        var existingIds = await context.DeadLetters
            .AsNoTracking()
            .Where(d => incomingIds.Contains(d.MessageId))
            .Select(d => d.MessageId)
            .ToHashSetAsync(cancellationToken);

        var newDeadLetters = new List<DeadLetter>(Math.Max(0, uniqueMessages.Count - existingIds.Count));
        var newMessageIds = new HashSet<string>(Math.Max(0, uniqueMessages.Count - existingIds.Count));
        HashSet<string>? supersededIds = null;

        foreach (var (messageId, message) in uniqueMessages)
        {
            if (existingIds.Contains(messageId))
            {
                continue;
            }

            newMessageIds.Add(messageId);

            if (TryReadRequeuedDeadLetterId(message.ApplicationProperties) is { } requeuedDeadLetterId)
            {
                (supersededIds ??= []).Add(requeuedDeadLetterId);
            }

            newDeadLetters.Add(new DeadLetter
            {
                MessageId = messageId,
                ProviderName = providerName,
                QueueName = queueName,
                SubscriptionName = subscriptionName,
                MessageBody = message.RawBody,
                MessageProperties = JsonSerializer.Serialize(message.ApplicationProperties),
                DeadLetteredAt = message.EnqueuedTime,
                DeadLetterReason = message.DeadLetterReason,
                DeadLetterErrorDescription = message.DeadLetterErrorDescription
            });
        }

        if (newDeadLetters.Count > 0)
        {
            supersededIds?.ExceptWith(newMessageIds);

            if (supersededIds is { Count: > 0 })
            {
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

                await context.DeadLetters.AddRangeAsync(newDeadLetters, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);

                await context.DeadLetters
                    .Where(d => supersededIds.Contains(d.MessageId) && d.Status == DeadLetterStatus.Requeued)
                    .ExecuteDeleteAsync(cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }
            else
            {
                await context.DeadLetters.AddRangeAsync(newDeadLetters, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);
            }

            foreach (var deadLetter in newDeadLetters)
            {
                deadLetterEvents.DeadLetterRecorded(deadLetter.MessageId, providerName, queueName, subscriptionName);
            }
        }
    }

    private static string? TryReadRequeuedDeadLetterId(IReadOnlyDictionary<string, object> applicationProperties)
    {
        if (!applicationProperties.TryGetValue(FlowlyMessageProperties.RequeuedDeadLetterId, out var rawValue))
            return null;

        var text = CustomMessageProperties.ToText(rawValue);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string ResolveMessageId(string? messageId)
        => string.IsNullOrWhiteSpace(messageId) ? Guid.NewGuid().ToString() : messageId;
}