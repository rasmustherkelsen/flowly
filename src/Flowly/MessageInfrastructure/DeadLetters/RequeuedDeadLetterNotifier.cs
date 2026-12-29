using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.Logging;

namespace Flowly.MessageInfrastructure.DeadLetters;

internal sealed class RequeuedDeadLetterNotifier(
    IMessageBusClientRegistry clientRegistry,
    ITopologyNameResolver topologyNameResolver,
    ILogger<RequeuedDeadLetterNotifier> logger) : IRequeuedDeadLetterNotifier
{
    private readonly string _queueName = topologyNameResolver.ResolveQueueName<FlowlysysDeadLetterRequeueSucceededMessage>();

    public async Task NotifySucceeded(string providerName, string deadLetterMessageId, CancellationToken cancellationToken = default)
    {
        try
        {
            var client = clientRegistry.GetClient(providerName);
            var sender = await client.CreateMessageBusSender(_queueName);

            await sender.SendMessage(
                new FlowlysysDeadLetterRequeueSucceededMessage(deadLetterMessageId),
                MessageProperties.Empty,
                cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to notify dead letter tracker that requeued message '{DeadLetterMessageId}' succeeded on provider '{ProviderName}'",
                deadLetterMessageId,
                providerName);
        }
    }
}
