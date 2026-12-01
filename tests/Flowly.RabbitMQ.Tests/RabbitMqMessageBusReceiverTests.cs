using System.Collections;
using System.Text.Json;
using Flowly.RabbitMQ;
using Flowly.RabbitMQ.Tests.Fakes;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqMessageBusReceiverTests
{
    public class ReceiveMessages
    {
        [Fact]
        public async Task WhenNoMessagesArrive_ReturnsEmptyAfterTimeout()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            var result = await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 10,
                maxWaitTime: TimeSpan.FromMilliseconds(50));

            Assert.Empty(result);
        }

        [Fact]
        public async Task WhenMessagesArriveWithinTimeout_ReturnsDeliveredMessages()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            _ = Task.Run(async () =>
            {
                await fakeChannel.WaitForConsumerAsync();
                await fakeChannel.DeliverAsync(1, new TestMessage("hello"));
                await fakeChannel.DeliverAsync(2, new TestMessage("world"));
            });

            var result = await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 2,
                maxWaitTime: TimeSpan.FromSeconds(5));

            Assert.Equal(2, result.Count);
            Assert.Equal("hello", result.ElementAt(0).Body.Value);
            Assert.Equal("world", result.ElementAt(1).Body.Value);
        }

        [Fact]
        public async Task WhenBatchIsFull_ReturnsWithoutWaitingForTimeout()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            _ = Task.Run(async () =>
            {
                await fakeChannel.WaitForConsumerAsync();
                await fakeChannel.DeliverAsync(1, new TestMessage("a"));
                await fakeChannel.DeliverAsync(2, new TestMessage("b"));
            });

            var result = await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 2,
                maxWaitTime: TimeSpan.FromSeconds(30));

            Assert.Equal(2, result.Count);
        }

        [Fact]
        public async Task WhenCancelled_ReturnsMessagesCollectedSoFar()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            using var cts = new CancellationTokenSource();

            _ = Task.Run(async () =>
            {
                await fakeChannel.WaitForConsumerAsync();
                await fakeChannel.DeliverAsync(1, new TestMessage("only-one"));
                cts.Cancel();
            });

            var result = await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 10,
                maxWaitTime: TimeSpan.FromSeconds(5),
                cancellationToken: cts.Token);

            Assert.Single(result);
            Assert.Equal("only-one", result.Single().Body.Value);
        }

        [Fact]
        public async Task SetsQosPrefetchToMaxMessagesBeforeProcessing()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 15,
                maxWaitTime: TimeSpan.FromMilliseconds(10));

            Assert.Equal(15, fakeChannel.LastPrefetchCount);
        }

        [Fact]
        public async Task DoesNotCancelConsumerAfterCollecting()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 5,
                maxWaitTime: TimeSpan.FromMilliseconds(10));

            Assert.False(fakeChannel.ConsumerWasCancelled);
        }

        [Fact]
        public async Task CancelsConsumerOnDispose()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 5,
                maxWaitTime: TimeSpan.FromMilliseconds(10));

            await receiver.DisposeAsync();

            Assert.True(fakeChannel.ConsumerWasCancelled);
        }

        [Fact]
        public async Task ReusesSameConsumerAcrossMultipleCalls()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 5,
                maxWaitTime: TimeSpan.FromMilliseconds(10));

            await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 5,
                maxWaitTime: TimeSpan.FromMilliseconds(10));

            Assert.Equal(1, fakeChannel.BasicConsumeCallCount);
        }

        [Fact]
        public async Task WhenMessagesArriveAcrossSeparateCalls_DeliversEachCallsMessagesWithoutLoss()
        {
            var fakeChannel = new FakeChannel();
            var receiver = new RabbitMqMessageBusReceiver(fakeChannel, "test-queue");

            _ = Task.Run(async () =>
            {
                await fakeChannel.WaitForConsumerAsync();
                await fakeChannel.DeliverAsync(1, new TestMessage("first"));
            });

            var firstResult = await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 1,
                maxWaitTime: TimeSpan.FromSeconds(5));

            Assert.Single(firstResult);
            Assert.Equal("first", firstResult.Single().Body.Value);

            await fakeChannel.DeliverAsync(2, new TestMessage("second"));

            var secondResult = await receiver.ReceiveMessages<TestMessage>(
                maxMessagesBeforeProcessing: 1,
                maxWaitTime: TimeSpan.FromSeconds(5));

            Assert.Single(secondResult);
            Assert.Equal("second", secondResult.Single().Body.Value);
        }
    }

    public class ChannelClosedByBroker
    {
        [Fact]
        public async Task ConsumesOnANewChannelWithTheSamePrefetch()
        {
            var original = new RecoverableChannel();
            var replacement = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(original, new RecordingLogger(), replacement);
            await receiver.ReceiveMessages<TestMessage>(15, TimeSpan.FromMilliseconds(10));

            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);

            Assert.Equal("test-queue", replacement.ConsumedQueue);
            Assert.Equal((ushort)15, replacement.PrefetchCount);
        }

        [Fact]
        public async Task DropsTheBufferedDeliveriesOfTheClosedChannel()
        {
            var original = new RecoverableChannel();
            var replacement = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(original, new RecordingLogger(), replacement);
            await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromMilliseconds(10));
            await original.Deliver(1, new TestMessage("buffered"));

            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);
            await replacement.Deliver(1, new TestMessage("redelivered"));

            var result = await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromSeconds(5));

            Assert.Equal("redelivered", Assert.Single(result).Body.Value);
        }

        [Fact]
        public async Task LogsTheDroppedDeliveriesAsAWarning()
        {
            var original = new RecoverableChannel();
            var replacement = new RecoverableChannel();
            var logger = new RecordingLogger();
            var receiver = CreateRecoveringReceiver(original, logger, replacement);
            await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromMilliseconds(10));
            await original.Deliver(1, new TestMessage("a"));
            await original.Deliver(2, new TestMessage("b"));
            await original.RaiseChannelShutdown(BrokerClose());

            await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromMilliseconds(10));

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.StartsWith("Dropped 2 buffered messages of queue test-queue"));
        }

        [Fact]
        public async Task AcknowledgesTheNextBatchOnTheNewChannel()
        {
            var original = new RecoverableChannel();
            var replacement = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(original, new RecordingLogger(), replacement);
            await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromMilliseconds(10));
            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);
            await replacement.Deliver(7, new TestMessage("next"));

            var result = await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromSeconds(5));
            await receiver.CompleteMessages(result);

            Assert.Equal([7UL], replacement.AcknowledgedDeliveryTags);
            Assert.Empty(original.AcknowledgedDeliveryTags);
        }
    }

    public class ConnectionLost
    {
        [Fact]
        public async Task DropsTheDeliveriesBufferedBeforeTheConnectionRecovered()
        {
            var channel = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(channel, new RecordingLogger(), isConnectionOpen: false);
            await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromMilliseconds(10));
            await channel.Deliver(1, new TestMessage("buffered"));

            await channel.LoseConnection();
            channel.RecoverConnection();
            await channel.Deliver(1, new TestMessage("redelivered"));

            var result = await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromSeconds(5));

            Assert.Equal("redelivered", Assert.Single(result).Body.Value);
        }

        [Fact]
        public async Task LogsTheDroppedDeliveriesAsAWarning()
        {
            var channel = new RecoverableChannel();
            var logger = new RecordingLogger();
            var receiver = CreateRecoveringReceiver(channel, logger, isConnectionOpen: false);
            await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromMilliseconds(10));
            await channel.Deliver(1, new TestMessage("a"));
            await channel.Deliver(2, new TestMessage("b"));
            await channel.LoseConnection();
            channel.RecoverConnection();

            await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromMilliseconds(10));

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.StartsWith("Dropped 2 buffered messages of queue test-queue"));
        }

        [Fact]
        public async Task DropsADeliveryDispatchedAfterTheConnectionWasLost()
        {
            var channel = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(channel, new RecordingLogger(), isConnectionOpen: false);
            await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromMilliseconds(10));
            await channel.LoseConnection();
            await channel.Deliver(1, new TestMessage("dispatched-late"));
            channel.RecoverConnection();
            await channel.Deliver(1, new TestMessage("redelivered"));

            var result = await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromSeconds(5));

            Assert.Equal("redelivered", Assert.Single(result).Body.Value);
        }

        [Fact]
        public async Task KeepsConsumingOnTheSameChannel()
        {
            var channel = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(channel, new RecordingLogger(), isConnectionOpen: false);
            await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromMilliseconds(10));
            await channel.LoseConnection();
            channel.RecoverConnection();
            await channel.Deliver(3, new TestMessage("next"));

            var result = await receiver.ReceiveMessages<TestMessage>(1, TimeSpan.FromSeconds(5));
            await receiver.CompleteMessages(result);

            Assert.Equal([3UL], channel.AcknowledgedDeliveryTags);
        }
    }

    public class CompleteMessages
    {
        [Fact]
        public async Task WithOpenChannel_AcknowledgesEveryMessage()
        {
            var channel = new RecoverableChannel();
            var receiver = CreateRecoveringReceiver(channel, new RecordingLogger());
            await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromMilliseconds(10));
            await channel.Deliver(1, new TestMessage("a"));
            await channel.Deliver(2, new TestMessage("b"));
            var result = await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromSeconds(5));

            await receiver.CompleteMessages(result);

            Assert.Equal([1UL, 2UL], channel.AcknowledgedDeliveryTags);
        }

        [Fact]
        public async Task WhenTheBrokerClosedTheChannelDuringTheBatch_SkipsTheAcknowledgementAndLogsAWarning()
        {
            var original = new RecoverableChannel();
            var replacement = new RecoverableChannel();
            var logger = new RecordingLogger();
            var receiver = CreateRecoveringReceiver(original, logger, replacement);
            await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromMilliseconds(10));
            await original.Deliver(1, new TestMessage("a"));
            await original.Deliver(2, new TestMessage("b"));
            var result = await receiver.ReceiveMessages<TestMessage>(2, TimeSpan.FromSeconds(5));
            await original.RaiseChannelShutdown(BrokerClose());

            await receiver.CompleteMessages(result);

            Assert.Empty(original.AcknowledgedDeliveryTags);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.StartsWith("2 messages of queue test-queue were not acknowledged"));
        }
    }

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private static RabbitMqMessageBusReceiver CreateRecoveringReceiver(RecoverableChannel original, RecordingLogger logger, params RecoverableChannel[] replacements)
        => CreateRecoveringReceiver(original, logger, isConnectionOpen: true, replacements);

    private static RabbitMqMessageBusReceiver CreateRecoveringReceiver(RecoverableChannel original, RecordingLogger logger, bool isConnectionOpen)
        => CreateRecoveringReceiver(original, logger, isConnectionOpen, []);

    private static RabbitMqMessageBusReceiver CreateRecoveringReceiver(RecoverableChannel original, RecordingLogger logger, bool isConnectionOpen, RecoverableChannel[] replacements)
    {
        var queue = new Queue<RecoverableChannel>(replacements);

        return new RabbitMqMessageBusReceiver(
            original,
            "test-queue",
            new RabbitMqChannelRecoverySettings(
                _ => Task.FromResult<IChannel?>(queue.Dequeue()),
                () => isConnectionOpen,
                () => logger,
                TimeSpan.FromMilliseconds(10)));
    }

    private static ShutdownEventArgs ConnectionLoss() => new(ShutdownInitiator.Library, 541, "Unexpected Exception");

    private static ShutdownEventArgs BrokerClose() => new(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out");

    private record TestMessage(string Value);

    private sealed class RecoverableChannel : ChannelStub
    {
        private readonly TaskCompletionSource _consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<ulong> _acknowledgedDeliveryTags = [];
        private IAsyncBasicConsumer? _consumer;
        private CancellationTokenSource _dispatcherShutdown = new();
        private bool _connectionRecovered;

        public Task Consumed => _consumed.Task;

        public override bool IsClosed => !_connectionRecovered && base.IsClosed;

        public Task LoseConnection()
        {
            _dispatcherShutdown.Cancel();

            return RaiseChannelShutdown(ConnectionLoss());
        }

        public void RecoverConnection()
        {
            _dispatcherShutdown = new CancellationTokenSource();
            _connectionRecovered = true;
        }

        public string? ConsumedQueue { get; private set; }
        public ushort? PrefetchCount { get; private set; }
        public IReadOnlyList<ulong> AcknowledgedDeliveryTags => _acknowledgedDeliveryTags;

        public override Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default)
        {
            PrefetchCount = prefetchCount;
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
            ConsumedQueue = queue;
            _consumer = consumer;
            _consumed.TrySetResult();
            return Task.FromResult("consumer-tag");
        }

        public override Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public override ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default)
        {
            _acknowledgedDeliveryTags.Add(deliveryTag);
            return ValueTask.CompletedTask;
        }

        public Task Deliver(ulong deliveryTag, TestMessage message)
            => _consumer!.HandleBasicDeliverAsync(
                "consumer-tag",
                deliveryTag,
                redelivered: false,
                exchange: "",
                routingKey: "test-queue",
                properties: new BasicProperties(),
                body: JsonSerializer.SerializeToUtf8Bytes(message),
                cancellationToken: _dispatcherShutdown.Token);
    }

    private class FakeChannel : IChannel
    {
        private IAsyncBasicConsumer? _consumer;
        private string _consumerTag = "fake-consumer-tag";
        private readonly SemaphoreSlim _consumerRegistered = new(0, 1);

        public ushort LastPrefetchCount { get; private set; }
        public bool ConsumerWasCancelled { get; private set; }
        public int BasicConsumeCallCount { get; private set; }

        public Task WaitForConsumerAsync() => _consumerRegistered.WaitAsync();

        public async Task DeliverAsync<TBody>(ulong deliveryTag, TBody body)
        {
            var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(body);
            var properties = new BasicProperties();

            await _consumer!.HandleBasicDeliverAsync(
                _consumerTag,
                deliveryTag,
                redelivered: false,
                exchange: "",
                routingKey: "test-queue",
                properties: properties,
                body: bodyBytes,
                cancellationToken: CancellationToken.None);
        }

        public Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default)
        {
            LastPrefetchCount = prefetchCount;
            return Task.CompletedTask;
        }

        public Task<string> BasicConsumeAsync(string queue, bool autoAck, string consumerTag, bool noLocal, bool exclusive, IDictionary<string, object?>? arguments, IAsyncBasicConsumer consumer, CancellationToken cancellationToken = default)
        {
            BasicConsumeCallCount++;
            _consumer = consumer;
            _consumerRegistered.Release();
            return Task.FromResult(_consumerTag);
        }

        public Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default)
        {
            ConsumerWasCancelled = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync(ushort replyCode, string replyText, bool abort, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(ShutdownEventArgs reason, bool abort) => Task.CompletedTask;
        public Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken) => Task.CompletedTask;

        public int ChannelNumber => 1;
        public ShutdownEventArgs? CloseReason => null;
        public TimeSpan ContinuationTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public string? CurrentQueue => null;
        public bool IsClosed => false;
        public bool IsOpen => true;

        public IAsyncBasicConsumer? DefaultConsumer { get; set; }

        public event AsyncEventHandler<BasicAckEventArgs>? BasicAcksAsync { add { } remove { } }
        public event AsyncEventHandler<BasicNackEventArgs>? BasicNacksAsync { add { } remove { } }
        public event AsyncEventHandler<BasicReturnEventArgs>? BasicReturnAsync { add { } remove { } }
        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync { add { } remove { } }
        public event AsyncEventHandler<ShutdownEventArgs>? ChannelShutdownAsync { add { } remove { } }
        public event AsyncEventHandler<FlowControlEventArgs>? FlowControlAsync { add { } remove { } }

        public ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask BasicRejectAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public Task<BasicGetResult?> BasicGetAsync(string queue, bool autoAck, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default) where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default) where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask<ulong> GetNextPublishSequenceNumberAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> ConsumerCountAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> MessageCountAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeDeclareAsync(string exchange, string type, bool durable, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeDeclarePassiveAsync(string exchange, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeDeleteAsync(string exchange, bool ifUnused, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeBindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeUnbindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<QueueDeclareOk> QueueDeclareAsync(string queue, bool durable, bool exclusive, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<QueueDeclareOk> QueueDeclarePassiveAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> QueueDeleteAsync(string queue, bool ifUnused, bool ifEmpty, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task QueueBindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task QueueUnbindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> QueuePurgeAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxSelectAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxCommitAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxRollbackAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
