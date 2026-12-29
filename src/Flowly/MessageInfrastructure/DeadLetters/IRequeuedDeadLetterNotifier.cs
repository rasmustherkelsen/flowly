namespace Flowly.MessageInfrastructure.DeadLetters;

internal interface IRequeuedDeadLetterNotifier
{
    Task NotifySucceeded(string providerName, string deadLetterMessageId, CancellationToken cancellationToken = default);
}

internal sealed class NullRequeuedDeadLetterNotifier : IRequeuedDeadLetterNotifier
{
    public static readonly NullRequeuedDeadLetterNotifier Instance = new();

    public Task NotifySucceeded(string providerName, string deadLetterMessageId, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
