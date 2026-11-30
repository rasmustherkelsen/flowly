using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ;

internal sealed class RabbitMqBrokerCancellableConsumer(IChannel channel, Func<RabbitMqBrokerCancellableConsumer, string, Task> onCancelledByBroker)
    : AsyncEventingBasicConsumer(channel)
{
    private int _cancelledByBroker;

    public bool IsCancelledByBroker => Volatile.Read(ref _cancelledByBroker) == 1;

    public override async Task HandleBasicCancelAsync(string consumerTag, CancellationToken cancellationToken = default)
    {
        var isFirstCancellation = Interlocked.Exchange(ref _cancelledByBroker, 1) == 0;
        await base.HandleBasicCancelAsync(consumerTag, cancellationToken);

        if (isFirstCancellation)
            await onCancelledByBroker(this, consumerTag);
    }
}
