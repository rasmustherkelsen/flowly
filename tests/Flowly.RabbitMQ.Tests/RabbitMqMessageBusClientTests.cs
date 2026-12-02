using Flowly.RabbitMQ.Tests.Fakes;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqMessageBusClientTests
{
    private static (FakeRabbitMqConnectionPool Pool, RabbitMqMessageBusClient Client) Build()
    {
        var pool = new FakeRabbitMqConnectionPool(
            new FakeConnection(new FakeChannel()),
            new FakeConnection(new FakeChannel()));

        return (pool, new RabbitMqMessageBusClient(pool));
    }

    public class ImplementsIStreamStartOffsetResolver
    {
        [Fact]
        public void ClientIsAStartOffsetResolver()
        {
            var (_, client) = Build();

            Assert.IsAssignableFrom<IStreamStartOffsetResolver>(client);
        }
    }

    public class ResolveStartOffset
    {
        [Fact]
        public async Task WithOffset_ReturnsItWithoutOpeningAChannel()
        {
            var (pool, client) = Build();

            var startOffset = await client.ResolveStartOffset("orders", null, StartPosition.Offset(9), CancellationToken.None);

            Assert.Equal(9, startOffset);
            Assert.Equal(0, pool.ConsumerConnection.CreateChannelCallCount);
        }
    }

    public class CreateReceiver
    {
        [Fact]
        public async Task UsesConsumerConnection()
        {
            var (pool, client) = Build();

            await client.CreateReceiver("test-queue");

            Assert.Equal(1, pool.ConsumerConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.PublisherConnection.CreateChannelCallCount);
        }
    }

    public class CreateEventPublisher
    {
        [Fact]
        public async Task EnablesPublisherConfirmations()
        {
            var (pool, client) = Build();

            await client.CreateEventPublisher("test-topic");

            Assert.True(pool.PublisherConnection.LastCreateChannelOptions?.PublisherConfirmationsEnabled);
            Assert.True(pool.PublisherConnection.LastCreateChannelOptions?.PublisherConfirmationTrackingEnabled);
        }
    }

    public class CreateProcessor
    {
        [Fact]
        public async Task UsesConsumerConnection()
        {
            var (pool, client) = Build();

            await client.CreateProcessor<TestMessage>("test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            Assert.Equal(1, pool.ConsumerConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.PublisherConnection.CreateChannelCallCount);
        }
    }

    public class CreateStreamProcessor
    {
        private static (ConsumeCapturingChannel Channel, RabbitMqMessageBusClient Client, FakeRabbitMqConnectionPool Pool) BuildWithCapturingChannel()
        {
            var channel = new ConsumeCapturingChannel();
            var pool = new FakeRabbitMqConnectionPool(
                new FakeConnection(new FakeChannel()),
                new FakeConnection(channel));

            return (channel, new RabbitMqMessageBusClient(pool), pool);
        }

        [Fact]
        public async Task UsesConsumerConnection()
        {
            var (_, client, pool) = BuildWithCapturingChannel();

            await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.First(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            Assert.Equal(1, pool.ConsumerConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.PublisherConnection.CreateChannelCallCount);
        }

        [Fact]
        public async Task WithSeveralMessagesBeforeProcessing_DispatchesDeliveriesOneAtATime()
        {
            var (_, client, pool) = BuildWithCapturingChannel();

            await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.First(), new MessageBusProcessorOptions(10, MessageBusReceiveMode.PeekLock));

            Assert.Equal((ushort)1, pool.ConsumerConnection.LastCreateChannelOptions?.ConsumerDispatchConcurrency);
        }

        [Fact]
        public async Task WithSeveralMessagesBeforeProcessing_KeepsPrefetchAtTheBatchSize()
        {
            var (channel, client, _) = BuildWithCapturingChannel();

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.First(), new MessageBusProcessorOptions(10, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal((ushort)10, channel.ReceivedPrefetchCount);
        }

        [Fact]
        public async Task WhenTheBrokerClosesTheChannel_DispatchesDeliveriesOneAtATimeOnTheNewChannel()
        {
            var (channel, client, pool) = BuildWithCapturingChannel();
            await using var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.First(), new MessageBusProcessorOptions(10, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            await channel.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED"));
            var reopenedChannelOptions = await pool.ConsumerConnection.ChannelCreated(2).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal((ushort)1, reopenedChannelOptions?.ConsumerDispatchConcurrency);
        }

        [Fact]
        public async Task WithFirst_ConsumesWithFirstOffset()
        {
            var (channel, client, _) = BuildWithCapturingChannel();

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.First(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal("first", channel.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WithLast_ConsumesAtTheResolvedOffset()
        {
            var channel = new ConsumeCapturingChannel();
            var resolver = new StubStartOffsetResolver { Result = 17 };
            var client = BuildWithResolver(channel, resolver);

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Last(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal(17L, channel.ReceivedArguments?["x-stream-offset"]);
            Assert.Equal(("test-stream", (int?)null, StartPosition.Last()), Assert.Single(resolver.Calls));
        }

        [Fact]
        public async Task WithLastOnAnEmptyStream_ConsumesAtOffsetZero()
        {
            var channel = new ConsumeCapturingChannel();
            var client = BuildWithResolver(channel, new StubStartOffsetResolver { Result = 0 });

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Last(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal(0L, channel.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WithLastThatCannotBeResolved_ConsumesWithNextOffset()
        {
            var channel = new ConsumeCapturingChannel();
            var client = BuildWithResolver(channel, new StubStartOffsetResolver { Result = null });

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Last(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal("next", channel.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WithLastWhoseResolutionThrows_ConsumesWithNextOffset()
        {
            var channel = new ConsumeCapturingChannel();
            var client = BuildWithResolver(channel, new StubStartOffsetResolver { ExceptionToThrow = new InvalidOperationException("probe failed") });

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Last(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal("next", channel.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WithOffsetOrTimestamp_DoesNotResolveAnOffset()
        {
            var resolver = new StubStartOffsetResolver { Result = 5 };
            var client = BuildWithResolver(new ConsumeCapturingChannel(), resolver);
            var options = new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock);

            await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Offset(3), options);
            await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Timestamp(DateTime.UtcNow), options);

            Assert.Empty(resolver.Calls);
        }

        [Fact]
        public async Task WithFirst_DoesNotResolveAnOffset()
        {
            var channel = new ConsumeCapturingChannel();
            var resolver = new StubStartOffsetResolver { Result = 5 };
            var client = BuildWithResolver(channel, resolver);

            await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.First(), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            Assert.Empty(resolver.Calls);
        }

        [Fact]
        public async Task WithOffset_ConsumesWithNumericOffset()
        {
            var (channel, client, _) = BuildWithCapturingChannel();

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Offset(42), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            Assert.Equal(42L, channel.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WithTimestamp_ConsumesWithAmqpTimestampInUnixSeconds()
        {
            var (channel, client, _) = BuildWithCapturingChannel();
            var timestamp = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Utc);

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Timestamp(timestamp), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            var amqpTimestamp = Assert.IsType<AmqpTimestamp>(channel.ReceivedArguments?["x-stream-offset"]);
            Assert.Equal(new DateTimeOffset(timestamp).ToUnixTimeSeconds(), amqpTimestamp.UnixTime);
        }

        [Fact]
        public async Task WithUnspecifiedKindTimestamp_TreatsItAsUtc()
        {
            var (channel, client, _) = BuildWithCapturingChannel();
            var timestamp = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Unspecified);

            var processor = await client.CreateStreamProcessor<TestMessage>("test-stream", StartPosition.Timestamp(timestamp), new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            await processor.StartProcessingMessages();

            var amqpTimestamp = Assert.IsType<AmqpTimestamp>(channel.ReceivedArguments?["x-stream-offset"]);
            Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc)).ToUnixTimeSeconds(), amqpTimestamp.UnixTime);
        }
    }

    public class CreateExecutionLaneProcessor
    {
        [Fact]
        public async Task UsesConsumerConnection()
        {
            var (pool, client) = Build();

            await client.CreateExecutionLaneProcessor("test-queue", "lane-1", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            Assert.Equal(1, pool.ConsumerConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.PublisherConnection.CreateChannelCallCount);
        }
    }

    public class CreateMessageBusSender
    {
        [Fact]
        public async Task UsesPublisherConnection()
        {
            var (pool, client) = Build();

            await client.CreateMessageBusSender("test-queue");

            Assert.Equal(1, pool.PublisherConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.ConsumerConnection.CreateChannelCallCount);
        }

        [Fact]
        public async Task ReturnsCachedSenderForSameQueue()
        {
            var (pool, client) = Build();

            var sender1 = await client.CreateMessageBusSender("test-queue");
            var sender2 = await client.CreateMessageBusSender("test-queue");

            Assert.Same(sender1, sender2);
            Assert.Equal(1, pool.PublisherConnection.CreateChannelCallCount);
        }

        [Fact]
        public async Task CreatesSeparateSendersForDifferentQueues()
        {
            var (_, client) = Build();

            var sender1 = await client.CreateMessageBusSender("queue-a");
            var sender2 = await client.CreateMessageBusSender("queue-b");

            Assert.NotSame(sender1, sender2);
        }

        [Fact]
        public async Task EnablesPublisherConfirmations()
        {
            var (pool, client) = Build();

            await client.CreateMessageBusSender("test-queue");

            Assert.True(pool.PublisherConnection.LastCreateChannelOptions?.PublisherConfirmationsEnabled);
            Assert.True(pool.PublisherConnection.LastCreateChannelOptions?.PublisherConfirmationTrackingEnabled);
        }
    }

    public class CreateDeadLetterReceiver
    {
        [Fact]
        public async Task UsesConsumerConnection()
        {
            var (pool, client) = Build();

            await client.CreateDeadLetterReceiver("test-queue");

            Assert.Equal(1, pool.ConsumerConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.PublisherConnection.CreateChannelCallCount);
        }
    }

    public class GetDeadLetterMessageCount
    {
        [Fact]
        public async Task UsesConsumerConnection()
        {
            var (pool, client) = Build();

            await client.GetDeadLetterMessageCount("test-queue");

            Assert.Equal(1, pool.ConsumerConnection.CreateChannelCallCount);
            Assert.Equal(0, pool.PublisherConnection.CreateChannelCallCount);
        }

        [Fact]
        public async Task ReturnsMessageCountFromBroker()
        {
            var channel = new FakeChannel { QueueDeclareResult = new QueueDeclareOk("test-queue.dead-letter", 17, 0) };
            var pool = new FakeRabbitMqConnectionPool(
                new FakeConnection(new FakeChannel()),
                new FakeConnection(channel));
            var client = new RabbitMqMessageBusClient(pool);

            var count = await client.GetDeadLetterMessageCount("test-queue");

            Assert.Equal(17, count);
        }
    }

    public class DisposeAsync
    {
        [Fact]
        public async Task ClosesAndDisposesEveryCachedSenderChannel()
        {
            var senderChannel = new FakeChannel();
            var eventChannel = new FakeChannel();
            var pool = new FakeRabbitMqConnectionPool(
                new FakeConnection(senderChannel),
                new FakeConnection(new FakeChannel()));
            var client = new RabbitMqMessageBusClient(pool);

            await client.CreateMessageBusSender("test-queue");

            await client.DisposeAsync();

            Assert.True(senderChannel.WasClosed);
            Assert.True(senderChannel.WasDisposed);
        }
    }

    private record TestMessage(string Value);

    private static RabbitMqMessageBusClient BuildWithResolver(ConsumeCapturingChannel channel, IStreamStartOffsetResolver resolver)
        => new(new FakeRabbitMqConnectionPool(new FakeConnection(new FakeChannel()), new FakeConnection(channel)), startOffsetResolver: resolver);

    private sealed class StubStartOffsetResolver : IStreamStartOffsetResolver
    {
        public long? Result { get; init; }

        public Exception? ExceptionToThrow { get; init; }

        public List<(string QueueName, int? Partition, StartPosition StartPosition)> Calls { get; } = [];

        public Task<long?> ResolveStartOffset(string queueName, int? partition, StartPosition startPosition, CancellationToken cancellationToken)
        {
            Calls.Add((queueName, partition, startPosition));
            return ExceptionToThrow is null ? Task.FromResult(Result) : Task.FromException<long?>(ExceptionToThrow);
        }
    }

    private sealed class ConsumeCapturingChannel : ChannelStub
    {
        public IDictionary<string, object?>? ReceivedArguments { get; private set; }
        public ushort ReceivedPrefetchCount { get; private set; }

        public override Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default)
        {
            ReceivedPrefetchCount = prefetchCount;
            return Task.CompletedTask;
        }

        public override Task<string> BasicConsumeAsync(
            string queue,
            bool autoAck,
            string consumerTag,
            bool noLocal,
            bool exclusive,
            IDictionary<string, object?>? arguments,
            IAsyncBasicConsumer consumer,
            CancellationToken cancellationToken = default)
        {
            ReceivedArguments = arguments;
            return Task.FromResult("consumer-tag");
        }
    }

    private class FakeChannel : IChannel
    {
        public QueueDeclareOk QueueDeclareResult { get; set; } = new("", 0, 0);
        public bool WasClosed { get; private set; }
        public bool WasDisposed { get; private set; }

        public Task<QueueDeclareOk> QueueDeclareAsync(string queue, bool durable, bool exclusive, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(QueueDeclareResult);
        }

        public int ChannelNumber => 1;
        public ShutdownEventArgs? CloseReason => null;
        public TimeSpan ContinuationTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public string? CurrentQueue => null;
        public bool IsClosed => false;
        public bool IsOpen => true;
        public IAsyncBasicConsumer? DefaultConsumer { get; set; }

        public event AsyncEventHandler<BasicAckEventArgs>? BasicAcksAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<BasicNackEventArgs>? BasicNacksAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<BasicReturnEventArgs>? BasicReturnAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<ShutdownEventArgs>? ChannelShutdownAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<FlowControlEventArgs>? FlowControlAsync
        {
            add { }
            remove { }
        }

        public ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask BasicRejectAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        public Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<string> BasicConsumeAsync(string queue, bool autoAck, string consumerTag, bool noLocal, bool exclusive, IDictionary<string, object?>? arguments, IAsyncBasicConsumer consumer, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<BasicGetResult?> BasicGetAsync(string queue, bool autoAck, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default) where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            throw new NotImplementedException();
        }

        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default) where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            throw new NotImplementedException();
        }

        public ValueTask<ulong> GetNextPublishSequenceNumberAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> ConsumerCountAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> MessageCountAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeDeclareAsync(string exchange, string type, bool durable, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeDeclarePassiveAsync(string exchange, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeDeleteAsync(string exchange, bool ifUnused, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeBindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeUnbindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<QueueDeclareOk> QueueDeclarePassiveAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> QueueDeleteAsync(string queue, bool ifUnused, bool ifEmpty, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task QueueBindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task QueueUnbindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> QueuePurgeAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TxSelectAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TxCommitAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TxRollbackAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task CloseAsync(ushort replyCode, string replyText, bool abort, CancellationToken cancellationToken = default)
        {
            WasClosed = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync(ShutdownEventArgs reason, bool abort)
        {
            WasClosed = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken)
        {
            WasClosed = true;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}