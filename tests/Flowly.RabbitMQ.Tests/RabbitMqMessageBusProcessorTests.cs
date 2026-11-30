using Flowly.RabbitMQ.Tests.Fakes;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqMessageBusProcessorTests
{
    public class StartProcessingMessages
    {
        [Fact]
        public async Task WithoutConsumeArguments_PassesNullArguments()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            await processor.StartProcessingMessages();

            Assert.Equal("test-queue", channel.ReceivedQueue);
            Assert.Null(channel.ReceivedArguments);
        }

        [Fact]
        public async Task WithStreamResumeOffset_ConsumesFromTheStartOffset()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = CreateStreamProcessor(channel, "first");

            await processor.StartProcessingMessages();

            Assert.Equal("first", channel.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WithPeekLock_ConsumesWithoutAutoAck()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            await processor.StartProcessingMessages();

            Assert.False(channel.ReceivedAutoAck);
        }

        [Fact]
        public async Task SetsPrefetchFromMaxConcurrentCalls()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(5, MessageBusReceiveMode.PeekLock));

            await processor.StartProcessingMessages();

            Assert.Equal((ushort)5, channel.ReceivedPrefetchCount);
        }
    }

    public class ReceivedAsync
    {
        [Fact]
        public async Task WhileAProcessMessageHandlerIsPending_TheDeliveryDoesNotComplete()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            processor.ProcessMessage += (_, _) => pending.Task;
            await processor.StartProcessingMessages();

            var delivery = channel.Deliver(1);

            Assert.False(delivery.IsCompleted);

            pending.SetResult();
            await delivery.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    public class StreamChannelClosedByBroker
    {
        [Fact]
        public async Task AfterDeliveriesWereHandedOver_ResumesAfterTheLastHandedOverOffset()
        {
            var original = new ConsumeCapturingChannel();
            var replacement = new ConsumeCapturingChannel();
            var processor = CreateStreamProcessor(original, "first", replacement);
            processor.ProcessMessage += (_, _) => Task.CompletedTask;
            await processor.StartProcessingMessages();
            await original.Deliver(1, streamOffset: 40);
            await original.Deliver(2, streamOffset: 41);

            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);

            Assert.Equal(42L, replacement.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task BeforeAnyDeliveryWasHandedOver_ResumesFromTheStartOffset()
        {
            var original = new ConsumeCapturingChannel();
            var replacement = new ConsumeCapturingChannel();
            var processor = CreateStreamProcessor(original, 17L, replacement);
            await processor.StartProcessingMessages();

            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);

            Assert.Equal(17L, replacement.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WhenADeliveryWasNotHandedOver_ResumesAtThatOffset()
        {
            var original = new ConsumeCapturingChannel();
            var replacement = new ConsumeCapturingChannel();
            var processor = CreateStreamProcessor(original, "first", replacement);
            processor.ProcessMessage += (received, _) => received.Properties.StreamOffset == 41 ? Task.FromException(new OperationCanceledException()) : Task.CompletedTask;
            await processor.StartProcessingMessages();
            await original.Deliver(1, streamOffset: 40);
            await original.Deliver(2, streamOffset: 41);
            await original.Deliver(3, streamOffset: 42);

            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);

            Assert.Equal(41L, replacement.ReceivedArguments?["x-stream-offset"]);
        }

        [Fact]
        public async Task WhenClosedAgainBeforeAnyDelivery_ResumesAtTheSameOffset()
        {
            var original = new ConsumeCapturingChannel();
            var firstReplacement = new ConsumeCapturingChannel();
            var secondReplacement = new ConsumeCapturingChannel();
            var processor = CreateStreamProcessor(original, "first", firstReplacement, secondReplacement);
            processor.ProcessMessage += (_, _) => Task.CompletedTask;
            await processor.StartProcessingMessages();
            await original.Deliver(1, streamOffset: 40);
            await original.RaiseChannelShutdown(BrokerClose());
            await firstReplacement.Consumed.WaitAsync(WaitLimit);

            await firstReplacement.RaiseChannelShutdown(BrokerClose());
            await secondReplacement.Consumed.WaitAsync(WaitLimit);

            Assert.Equal(41L, secondReplacement.ReceivedArguments?["x-stream-offset"]);
        }
    }

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private static RabbitMqMessageBusProcessor<TestMessage> CreateStreamProcessor(ConsumeCapturingChannel original, object startOffset, params ConsumeCapturingChannel[] replacements)
    {
        var queue = new Queue<ConsumeCapturingChannel>(replacements);

        return new RabbitMqMessageBusProcessor<TestMessage>(
            original,
            "test-stream",
            new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock),
            new RabbitMqStreamResumeOffset(startOffset),
            new RabbitMqChannelRecoverySettings(
                _ => Task.FromResult<IChannel?>(queue.Dequeue()),
                () => true,
                () => new RecordingLogger(),
                TimeSpan.FromMilliseconds(10)));
    }

    private static ShutdownEventArgs BrokerClose() => new(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out");

    private record TestMessage(string Value);

    private sealed class ConsumeCapturingChannel : ChannelStub
    {
        private readonly TaskCompletionSource _consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IAsyncBasicConsumer? _consumer;

        public Task Consumed => _consumed.Task;

        public string? ReceivedQueue { get; private set; }
        public bool? ReceivedAutoAck { get; private set; }
        public IDictionary<string, object?>? ReceivedArguments { get; private set; }
        public ushort? ReceivedPrefetchCount { get; private set; }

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
            ReceivedQueue = queue;
            ReceivedAutoAck = autoAck;
            ReceivedArguments = arguments;
            _consumer = consumer;
            _consumed.TrySetResult();
            return Task.FromResult("consumer-tag");
        }

        public override Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task Deliver(ulong deliveryTag, long? streamOffset = null)
            => _consumer!.HandleBasicDeliverAsync(
                "consumer-tag",
                deliveryTag,
                redelivered: false,
                exchange: "",
                routingKey: "test-queue",
                properties: new BasicProperties { Headers = streamOffset is null ? null : new Dictionary<string, object?> { ["x-stream-offset"] = streamOffset.Value } },
                body: ReadOnlyMemory<byte>.Empty,
                cancellationToken: CancellationToken.None);
    }
}
