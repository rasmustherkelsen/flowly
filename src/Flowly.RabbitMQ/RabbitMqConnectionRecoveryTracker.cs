using RabbitMQ.Client;

namespace Flowly.RabbitMQ;

internal sealed class RabbitMqConnectionRecoveryTracker
{
    private int _recovering;

    public RabbitMqConnectionRecoveryTracker(IConnection connection)
    {
        connection.ConnectionShutdownAsync += (_, args) =>
        {
            if (args.Initiator != ShutdownInitiator.Application)
                Volatile.Write(ref _recovering, 1);

            return Task.CompletedTask;
        };

        connection.RecoverySucceededAsync += (_, _) =>
        {
            Volatile.Write(ref _recovering, 0);

            return Task.CompletedTask;
        };
    }

    public bool IsRecovering => Volatile.Read(ref _recovering) == 1;
}
