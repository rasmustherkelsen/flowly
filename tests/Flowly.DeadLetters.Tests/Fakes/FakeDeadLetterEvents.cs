using Flowly.DeadLetters.Telemetry;

namespace Flowly.DeadLetters.Tests.Fakes;

internal sealed class FakeDeadLetterEvents : IDeadLetterEvents
{
    public List<RecordedDeadLetter> Recorded { get; } = [];

    public List<SucceededDeadLetter> RequeueSucceeded { get; } = [];

    public void DeadLetterRecorded(string messageId, string providerName, string queueName, string? subscriptionName) =>
        Recorded.Add(new RecordedDeadLetter(messageId, providerName, queueName, subscriptionName));

    public void DeadLetterRequeueSucceeded(string messageId, string? providerName, string queueName, string? subscriptionName, string? requeuedBy) =>
        RequeueSucceeded.Add(new SucceededDeadLetter(messageId, providerName, queueName, subscriptionName, requeuedBy));

    internal sealed record RecordedDeadLetter(string MessageId, string ProviderName, string QueueName, string? SubscriptionName);

    internal sealed record SucceededDeadLetter(string MessageId, string? ProviderName, string QueueName, string? SubscriptionName, string? RequeuedBy);
}
