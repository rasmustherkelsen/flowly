using System.Collections.Concurrent;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;

namespace Flowly.RabbitMQ;

internal class RabbitMqMessageBusClient(IRabbitMqConnectionPool connectionPool, long? maxMessageSizeBytes = null, StreamQueueManifest? streamQueueManifest = null, IStreamStartOffsetResolver? startOffsetResolver = null)
    : IMessageBusClient, IEventCapableMessageBusClient, IPartitionedStreamCapableMessageBusClient, IStreamStartOffsetResolver, IAsyncDisposable
{
    private readonly SemaphoreSlim _senderLock = new(1, 1);
    private readonly ConcurrentDictionary<string, IMessageBusSender> _senders = new();
    private readonly IStreamStartOffsetResolver _startOffsetResolver = startOffsetResolver ?? new RabbitMqStreamStartOffsetResolver(new RabbitMqStreamOffsetProbe(connectionPool));

    internal ILogger Logger { get; set; } = NullLogger.Instance;

    public async Task<IMessageBusSender> CreateEventPublisher(string topicName)
    {
        var key = $"exchange:{topicName}";

        if (_senders.TryGetValue(key, out var existing))
            return existing;

        await _senderLock.WaitAsync();

        try
        {
            if (_senders.TryGetValue(key, out existing))
                return existing;

            var connection = await connectionPool.GetPublisherConnection();
            var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true));
            var publisher = new RabbitMqEventPublisher(topicName, channel, maxMessageSizeBytes);
            _senders[key] = publisher;
            return publisher;
        }
        finally
        {
            _senderLock.Release();
        }
    }

    public async Task<IMessageBusProcessor<TEvent>> CreateEventProcessor<TEvent>(
        string topicName,
        string subscriptionName,
        MessageBusProcessorOptions options)
    {
        var perHandlerQueueName = $"{topicName}.{subscriptionName}";
        var connection = await connectionPool.GetConsumerConnection();
        var channelOptions = new CreateChannelOptions(
            false,
            false,
            consumerDispatchConcurrency: (ushort)Math.Max(1, options.MaxConcurrentCalls));

        var channel = await connection.CreateChannelAsync(channelOptions);

        return new RabbitMqEventProcessor<TEvent>(channel, perHandlerQueueName, options, CreateRecoverySettings(connection, options.MaxConcurrentCalls));
    }

    public Task<IMessageBusSender> CreateEventRetrySender(string topicName, string subscriptionName)
    {
        var perHandlerQueueName = $"{topicName}.{subscriptionName}";
        return CreateMessageBusSender(perHandlerQueueName);
    }

    public async Task<IDeadLetterReceiver> CreateEventSubscriptionDeadLetterReceiver(string topicName, string subscriptionName)
    {
        var deadLetterQueueName = $"{topicName}.{subscriptionName}.dead-letter";
        var connection = await connectionPool.GetConsumerConnection();
        var channel = await connection.CreateChannelAsync();
        return new RabbitMqDeadLetterReceiver(channel, deadLetterQueueName);
    }

    public async Task<long> GetEventSubscriptionDeadLetterMessageCount(string topicName, string subscriptionName, CancellationToken cancellationToken = default)
    {
        var deadLetterQueueName = $"{topicName}.{subscriptionName}.dead-letter";
        var connection = await connectionPool.GetConsumerConnection(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        var result = await channel.QueueDeclareAsync(
            deadLetterQueueName,
            true,
            false,
            false,
            passive: true,
            cancellationToken: cancellationToken);

        return result.MessageCount;
    }

    public string MessagingSystem => "rabbitmq";

    public async Task<IMessageBusReceiver> CreateReceiver(string queueName)
    {
        var connection = await connectionPool.GetConsumerConnection();
        var channel = await connection.CreateChannelAsync(new CreateChannelOptions(false, false, consumerDispatchConcurrency: 1));

        return new RabbitMqMessageBusReceiver(channel, queueName, CreateRecoverySettings(connection, 1));
    }

    public async Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options)
    {
        var connection = await connectionPool.GetConsumerConnection();
        var channelOptions = new CreateChannelOptions(
            false,
            false,
            consumerDispatchConcurrency: (ushort)Math.Max(1, options.MaxConcurrentCalls));

        var channel = await connection.CreateChannelAsync(channelOptions);

        return new RabbitMqMessageBusProcessor<TMessage>(channel, queueName, options, recoverySettings: CreateRecoverySettings(connection, options.MaxConcurrentCalls));
    }

    public async Task<IMessageBusProcessor<TMessage>> CreateStreamProcessor<TMessage>(string queueName, StartPosition startPosition, MessageBusProcessorOptions options)
    {
        var initialOffset = await ResolveInitialStreamOffset(queueName, startPosition);
        var connection = await connectionPool.GetConsumerConnection();
        var channel = await connection.CreateChannelAsync(new CreateChannelOptions(false, false, consumerDispatchConcurrency: 1));
        var connectionRecovery = new RabbitMqConnectionRecoveryTracker(connection);

        return new RabbitMqMessageBusProcessor<TMessage>(
            channel,
            queueName,
            options,
            new RabbitMqStreamResumeOffset(initialOffset),
            CreateRecoverySettings(connection, 1, connectionRecovery) with { ResumeAfterConnectionLoss = true });
    }

    private async Task<object> ResolveInitialStreamOffset(string queueName, StartPosition startPosition)
        => await startPosition.Match<Task<object>>(
            first: () => Task.FromResult<object>("first"),
            last: async () => await ResolveLastToOffset(queueName) ?? "next",
            offset: offset => Task.FromResult<object>(offset),
            timestamp: timestamp => Task.FromResult<object>(AmqpStreamOffset.Timestamp(timestamp)));

    private async Task<object?> ResolveLastToOffset(string queueName)
    {
        const string message = "Could not resolve StartPosition.Last of stream queue '{QueueName}' to an offset; attaching at the next offset, so messages published while the connection is lost before the first delivery can be skipped.";

        try
        {
            var offset = await _startOffsetResolver.ResolveStartOffset(queueName, null, StartPosition.Last(), CancellationToken.None);
            if (offset is null) Logger.LogWarning(message, queueName);
            return offset;
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, message, queueName);
            return null;
        }
    }

    public async Task<IPartitionedStreamConsumer<TMessage>> CreatePartitionedStreamConsumer<TMessage>(
        string queueName,
        int partitionCount,
        Func<int, CancellationToken, Task<StartPosition>> resolveStartPosition,
        MessageBusProcessorOptions options,
        ILogger logger)
    {
        var streamSystem = await connectionPool.GetStreamSystem();
        return new RabbitMqPartitionedStreamConsumer<TMessage>(
            new RabbitMqSuperStreamConsumerFactory(streamSystem, queueName),
            queueName,
            options.ConsumerName ?? queueName,
            resolveStartPosition,
            logger);
    }

    public Task<long?> ResolveStartOffset(string queueName, int? partition, StartPosition startPosition, CancellationToken cancellationToken)
        => _startOffsetResolver.ResolveStartOffset(queueName, partition, startPosition, cancellationToken);

    public async Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options)
    {
        var connection = await connectionPool.GetConsumerConnection();
        var channelOptions = new CreateChannelOptions(
            false,
            false,
            consumerDispatchConcurrency: 1);

        var channel = await connection.CreateChannelAsync(channelOptions);

        return new RabbitMqExecutionLaneProcessor(channel, queueName, laneFilter, options, CreateRecoverySettings(connection, 1));
    }

    public async Task<IMessageBusSender> CreateMessageBusSender(string queueName)
    {
        if (_senders.TryGetValue(queueName, out var existing))
            return existing;

        await _senderLock.WaitAsync();

        try
        {
            if (_senders.TryGetValue(queueName, out existing))
                return existing;

            var connection = await connectionPool.GetPublisherConnection();
            var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true));
            var sender = new RabbitMqMessageBusSender(queueName, channel, maxMessageSizeBytes, streamQueueManifest);
            _senders[queueName] = sender;
            return sender;
        }
        finally
        {
            _senderLock.Release();
        }
    }

    public async Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName)
    {
        var connection = await connectionPool.GetConsumerConnection();
        var channel = await connection.CreateChannelAsync();
        return new RabbitMqDeadLetterReceiver(channel, $"{queueName}.dead-letter");
    }

    public async Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default)
    {
        var connection = await connectionPool.GetConsumerConnection(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        var result = await channel.QueueDeclareAsync(
            $"{queueName}.dead-letter",
            true,
            false,
            false,
            passive: true,
            cancellationToken: cancellationToken);

        return result.MessageCount;
    }

    private RabbitMqChannelRecoverySettings CreateRecoverySettings(IConnection connection, int maxConcurrentCalls, RabbitMqConnectionRecoveryTracker? connectionRecovery = null)
        => new(
            async cancellationToken => connection.IsOpen && connectionRecovery?.IsRecovering != true
                ? await connection.CreateChannelAsync(new CreateChannelOptions(false, false, consumerDispatchConcurrency: (ushort)Math.Max(1, maxConcurrentCalls)), cancellationToken)
                : null,
            () => connection.IsOpen && connectionRecovery?.IsRecovering != true,
            () => Logger,
            RabbitMqChannelRecoverySettings.DefaultRetryDelay);

    public async ValueTask DisposeAsync()
    {
        foreach (var sender in _senders.Values)
            if (sender is IAsyncDisposable disposableSender)
                await disposableSender.DisposeAsync();
    }
}