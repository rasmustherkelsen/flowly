using RabbitMQ.Client;

namespace Flowly.RabbitMQ;

internal sealed class RabbitMqLazyConnection(string uri, string clientProvidedName, Func<string, bool>? isUnrecoveredConsumerQueue = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is not null)
            return _connection;

        await _lock.WaitAsync(cancellationToken);

        try
        {
            if (_connection is not null)
                return _connection;

            var factory = new ConnectionFactory
            {
                Uri = new Uri(uri),
                AutomaticRecoveryEnabled = true,
                ClientProvidedName = clientProvidedName
            };

            if (isUnrecoveredConsumerQueue is not null)
                factory.TopologyRecoveryFilter = CreateTopologyRecoveryFilter(isUnrecoveredConsumerQueue);

            _connection = await factory.CreateConnectionAsync(cancellationToken);

            return _connection;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal static TopologyRecoveryFilter CreateTopologyRecoveryFilter(Func<string, bool> isUnrecoveredConsumerQueue)
        => new() { ConsumerFilter = consumer => !isUnrecoveredConsumerQueue(consumer.Queue) };

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.CloseAsync();
    }
}
