using Flowly.Transport;

namespace Flowly.DeadLetters.Services;

internal interface IDeadLetterBatchIngestor
{
    Task<bool> IngestForQueue(IDeadLetterReceiver receiver, IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string queueName, CancellationToken cancellationToken);

    Task<bool> IngestForEventSubscription(IDeadLetterReceiver receiver, IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string topicName, string subscriptionName, string displayName, CancellationToken cancellationToken);
}
