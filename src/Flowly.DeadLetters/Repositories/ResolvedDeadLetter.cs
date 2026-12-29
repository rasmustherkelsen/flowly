namespace Flowly.DeadLetters.Repositories;

internal sealed record ResolvedDeadLetter(
    string MessageId,
    string? ProviderName,
    string QueueName,
    string? SubscriptionName,
    string? RequeuedBy);
