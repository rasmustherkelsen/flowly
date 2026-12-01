using Flowly.RabbitMQ.Tests.Fakes;
using Flowly.Transport;
using RabbitMQ.Client;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqEventProcessorTests
{
    public class ReceivedAsync
    {
        [Fact]
        public async Task WhileTheHandlerOfAnEarlierDeliveryRuns_DoesNotStartTheRedelivery()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqEventProcessor<TestEvent>(channel, "orders.billing", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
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
            var first = channel.Deliver(1, firstDeliveryCancellation.Token);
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
        public async Task WhenTheDeliveryIsCancelledWhileWaitingForAFreeHandler_DoesNotHandleIt()
        {
            var channel = new ConsumeCapturingChannel();
            var processor = new RabbitMqEventProcessor<TestEvent>(channel, "orders.billing", new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));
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
            var waiting = channel.Deliver(2, waitingDeliveryCancellation.Token);

            await waitingDeliveryCancellation.CancelAsync();
            await waiting.WaitAsync(WaitLimit);
            releaseFirst.SetResult();
            await first.WaitAsync(WaitLimit);

            Assert.Equal(1, handled);
        }
    }

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private record TestEvent(string Value);

    private sealed class ConsumeCapturingChannel : ChannelStub
    {
        private IAsyncBasicConsumer? _consumer;

        public override Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default) => Task.CompletedTask;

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
            _consumer = consumer;
            return Task.FromResult("consumer-tag");
        }

        public Task Deliver(ulong deliveryTag, CancellationToken cancellationToken = default)
            => _consumer!.HandleBasicDeliverAsync(
                "consumer-tag",
                deliveryTag,
                redelivered: false,
                exchange: "",
                routingKey: "orders.billing",
                properties: new BasicProperties(),
                body: ReadOnlyMemory<byte>.Empty,
                cancellationToken: cancellationToken);
    }
}
