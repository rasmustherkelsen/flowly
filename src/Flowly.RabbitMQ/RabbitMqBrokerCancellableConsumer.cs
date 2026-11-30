using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ;

internal sealed class RabbitMqBrokerCancellableConsumer(IChannel channel, Func<RabbitMqBrokerCancellableConsumer, string, Task> onCancelledByBroker)
    : AsyncEventingBasicConsumer(channel)
{
    private bool _cancelledByBroker;

    public bool IsCancelledByBroker => Volatile.Read(ref _cancelledByBroker);

    public override async Task HandleBasicCancelAsync(string consumerTag, CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _cancelledByBroker, true);
        await base.HandleBasicCancelAsync(consumerTag, cancellationToken);
        await onCancelledByBroker(this, consumerTag);
    }
}
