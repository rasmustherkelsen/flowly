using Azure.Messaging.ServiceBus;
using Flowly.Transport;

namespace Flowly.AzureServiceBus;

internal class ServiceBusMessageBusReceiver(ServiceBusReceiver receiver) : IMessageBusReceiver
{
    public ValueTask DisposeAsync()
    {
        return receiver.DisposeAsync();
    }

    public async Task<IReadOnlyCollection<IReceivedMessage<TMessage>>> ReceiveMessages<TMessage>(int maxMessagesBeforeProcessing, TimeSpan maxWaitTime, CancellationToken cancellationToken = default)
    {
        var received = await receiver.ReceiveMessagesAsync(maxMessagesBeforeProcessing, maxWaitTime, cancellationToken);
        if (received.Count == 0)
        {
            return [];
        }

        var result = new IReceivedMessage<TMessage>[received.Count];
        for (var i = 0; i < received.Count; i++)
        {
            result[i] = new BatchReceivedMessage<TMessage>(receiver, received[i]);
        }

        return result;
    }

    public async Task CompleteMessages<TMessage>(IReadOnlyCollection<IReceivedMessage<TMessage>> messages, CancellationToken cancellationToken = default)
    {
        foreach (var receivedMessage in messages)
        {
            await receivedMessage.Complete(cancellationToken);
        }
    }
}