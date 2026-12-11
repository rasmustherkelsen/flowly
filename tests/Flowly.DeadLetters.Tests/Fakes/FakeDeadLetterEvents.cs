using Flowly.DeadLetters.Telemetry;

namespace Flowly.DeadLetters.Tests.Fakes;

internal sealed class FakeDeadLetterEvents : IDeadLetterEvents
{
    public List<RecordedDeadLetter> Recorded { get; } = [];

    public void DeadLetterRecorded(string messageId, string providerName, string queueName, string? subscriptionName) =>
        Recorded.Add(new RecordedDeadLetter(messageId, providerName, queueName, subscriptionName));

    internal sealed record RecordedDeadLetter(string MessageId, string ProviderName, string QueueName, string? SubscriptionName);
}
