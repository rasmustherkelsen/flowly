using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Telemetry;
using Flowly.MessageInfrastructure.DeadLetters;

namespace Flowly.DeadLetters.MessageHandlers;

[RetryPolicy(MaxRetries, RetryDelaySeconds)]
[DefaultMessageTimeToLive(QueueTimeToLive)]
internal sealed class DeadLetterRequeueSucceededHandler(
    IDeadLetterRepository repository,
    IDeadLetterEvents deadLetterEvents) : MessageHandler<FlowlysysDeadLetterRequeueSucceededMessage>
{
    private const int MaxRetries = 60;
    private const int RetryDelaySeconds = 10;
    private const string QueueTimeToLive = "14.00:00:00";

    public override async Task Handle(IMessageContext<FlowlysysDeadLetterRequeueSucceededMessage> messageContext)
    {
        var resolved = await repository.DeleteResolvedRequeued(
            messageContext.Message.DeadLetterMessageId,
            messageContext.CancellationToken);

        if (resolved is null)
            return;

        deadLetterEvents.DeadLetterRequeueSucceeded(
            resolved.MessageId,
            resolved.ProviderName,
            resolved.QueueName,
            resolved.SubscriptionName,
            resolved.RequeuedBy);
    }
}
