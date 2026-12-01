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

        [Fact]
        public async Task WhileTheHandlerOfAnEarlierDeliveryRuns_DoesNotStartTheNextBeyondMaxConcurrentCalls()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            var firstRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handled = 0;
            processor.ProcessMessage += async (_, _) =>
            {
                if (Interlocked.Increment(ref handled) == 1)
                {
                    firstRunning.SetResult();
                    await releaseFirst.Task;
                }
            };
            await processor.StartProcessingMessages();
            using var firstDeliveryCancellation = new CancellationTokenSource();
            var first = channel.Deliver(1, cancellationToken: firstDeliveryCancellation.Token);
            await firstRunning.Task.WaitAsync(WaitLimit);
            await firstDeliveryCancellation.CancelAsync();

            var redelivery = channel.Deliver(2);

            Assert.False(redelivery.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref handled));

            releaseFirst.SetResult();
            await Task.WhenAll(first, redelivery).WaitAsync(WaitLimit);

            Assert.Equal(2, handled);
        }

        [Fact]
        public async Task OnAStream_WhileAnEarlierHandOverRuns_DoesNotHandOverTheNextDeliveryEvenBelowMaxConcurrentCalls()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(
                channel,
                "test-stream",
                new MessageBusProcessorOptions(10, MessageBusReceiveMode.PeekLock),
                new RabbitMqStreamResumeOffset("first"));
            var firstRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handedOver = 0;
            processor.ProcessMessage += async (received, _) =>
            {
                Interlocked.Increment(ref handedOver);
                if (received.Properties.StreamOffset == 40)
                {
                    firstRunning.SetResult();
                    await releaseFirst.Task;
                }
            };
            await processor.StartProcessingMessages();
            var first = channel.Deliver(1, streamOffset: 40);
            await firstRunning.Task.WaitAsync(WaitLimit);

            var next = channel.Deliver(2, streamOffset: 41);

            Assert.False(next.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref handedOver));

            releaseFirst.SetResult();
            await Task.WhenAll(first, next).WaitAsync(WaitLimit);

            Assert.Equal(2, handedOver);
        }

        [Fact]
        public async Task BelowMaxConcurrentCalls_RunsHandlersConcurrently()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(2, MessageBusReceiveMode.PeekLock));
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = 0;
            var bothRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            processor.ProcessMessage += async (_, _) =>
            {
                if (Interlocked.Increment(ref running) == 2)
                    bothRunning.SetResult();

                await release.Task;
            };
            await processor.StartProcessingMessages();

            var first = channel.Deliver(1);
            var second = channel.Deliver(2);

            await bothRunning.Task.WaitAsync(WaitLimit);
            release.SetResult();
            await Task.WhenAll(first, second).WaitAsync(WaitLimit);
        }

        [Fact]
        public async Task WhenTheDeliveryIsCancelledWhileWaitingForAFreeHandler_DoesNotHandleIt()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handled = 0;
            processor.ProcessMessage += async (_, _) =>
            {
                if (Interlocked.Increment(ref handled) == 1)
                    await releaseFirst.Task;
            };
            await processor.StartProcessingMessages();
            var first = channel.Deliver(1);
            using var waitingDeliveryCancellation = new CancellationTokenSource();
            var waiting = channel.Deliver(2, cancellationToken: waitingDeliveryCancellation.Token);

            await waitingDeliveryCancellation.CancelAsync();
            await waiting.WaitAsync(WaitLimit);
            releaseFirst.SetResult();
            await first.WaitAsync(WaitLimit);

            Assert.Equal(1, handled);
        }

        [Fact]
        public async Task WithReceiveAndDelete_WhenTheDeliveryIsCancelledWhileWaitingForAFreeHandler_StillHandlesIt()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.ReceiveAndDelete));
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handled = 0;
            processor.ProcessMessage += async (_, _) =>
            {
                if (Interlocked.Increment(ref handled) == 1)
                    await releaseFirst.Task;
            };
            await processor.StartProcessingMessages();
            var first = channel.Deliver(1);
            using var waitingDeliveryCancellation = new CancellationTokenSource();
            var waiting = channel.Deliver(2, cancellationToken: waitingDeliveryCancellation.Token);

            await waitingDeliveryCancellation.CancelAsync();
            releaseFirst.SetResult();
            await Task.WhenAll(first, waiting).WaitAsync(WaitLimit);

            Assert.Equal(2, handled);
        }

        [Fact]
        public async Task WithReceiveAndDelete_WhenTheProcessorStopsWhileADeliveryWaitsForAFreeHandler_DoesNotHandleIt()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqMessageBusProcessor<TestMessage>(channel, "test-queue", new MessageBusProcessorOptions(1, MessageBusReceiveMode.ReceiveAndDelete));
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handled = 0;
            processor.ProcessMessage += async (_, _) =>
            {
                if (Interlocked.Increment(ref handled) == 1)
                    await releaseFirst.Task;
            };
            await processor.StartProcessingMessages();
            var first = channel.Deliver(1);
            var waiting = channel.Deliver(2);

            await processor.StopProcessing(CancellationToken.None);
            await waiting.WaitAsync(WaitLimit);
            releaseFirst.SetResult();
            await first.WaitAsync(WaitLimit);

            Assert.Equal(1, handled);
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
        public async Task WhenADeliveryWasCancelledWhileWaitingForAFreeHandler_ResumesAtThatOffset()
        {
            var original = new ConsumeCapturingChannel();
            var replacement = new ConsumeCapturingChannel();
            var processor = CreateStreamProcessor(original, "first", replacement);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            processor.ProcessMessage += (received, _) => received.Properties.StreamOffset == 40 ? releaseFirst.Task : Task.CompletedTask;
            await processor.StartProcessingMessages();
            var first = original.Deliver(1, streamOffset: 40);
            using var waitingDeliveryCancellation = new CancellationTokenSource();
            var waiting = original.Deliver(2, streamOffset: 41, waitingDeliveryCancellation.Token);
            await waitingDeliveryCancellation.CancelAsync();
            await waiting.WaitAsync(WaitLimit);
            releaseFirst.SetResult();
            await first.WaitAsync(WaitLimit);
            await original.Deliver(3, streamOffset: 42);

            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.Consumed.WaitAsync(WaitLimit);

            Assert.Equal(41L, replacement.ReceivedArguments?["x-stream-offset"]);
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

        public override Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task Deliver(ulong deliveryTag, long? streamOffset = null, CancellationToken cancellationToken = default)
            => _consumer!.HandleBasicDeliverAsync(
                "consumer-tag",
                deliveryTag,
                redelivered: false,
                exchange: "",
                routingKey: "test-queue",
                properties: new BasicProperties { Headers = streamOffset is null ? null : new Dictionary<string, object?> { ["x-stream-offset"] = streamOffset.Value } },
                body: ReadOnlyMemory<byte>.Empty,
                cancellationToken: cancellationToken);
    }
}
