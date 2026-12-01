using Flowly.RabbitMQ.Tests.Fakes;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqBrokerCancellableConsumerTests
{
    public class HandleBasicCancelAsync
    {
        [Fact]
        public async Task InvokesTheCallbackWithTheConsumerAndItsTag()
        {
            var recorder = new CancellationRecorder();
            var consumer = new RabbitMqBrokerCancellableConsumer(new ChannelStub(), recorder.Record);

            await consumer.HandleBasicCancelAsync("consumer-tag");

            var cancellation = Assert.Single(recorder.Cancellations);
            Assert.Same(consumer, cancellation.Consumer);
            Assert.Equal("consumer-tag", cancellation.ConsumerTag);
        }

        [Fact]
        public async Task MarksTheConsumerAsCancelledByTheBroker()
        {
            var consumer = new RabbitMqBrokerCancellableConsumer(new ChannelStub(), new CancellationRecorder().Record);

            await consumer.HandleBasicCancelAsync("consumer-tag");

            Assert.True(consumer.IsCancelledByBroker);
        }

        [Fact]
        public async Task MarksTheConsumerAsCancelledBeforeInvokingTheCallback()
        {
            var cancelledWhenNotified = false;
            RabbitMqBrokerCancellableConsumer? consumer = null;
            consumer = new RabbitMqBrokerCancellableConsumer(
                new ChannelStub(),
                (_, _) =>
                {
                    cancelledWhenNotified = consumer!.IsCancelledByBroker;
                    return Task.CompletedTask;
                });

            await consumer.HandleBasicCancelAsync("consumer-tag");

            Assert.True(cancelledWhenNotified);
        }

        [Fact]
        public async Task ForTheSameConsumerTwice_InvokesTheCallbackOnce()
        {
            var recorder = new CancellationRecorder();
            var consumer = new RabbitMqBrokerCancellableConsumer(new ChannelStub(), recorder.Record);

            await consumer.HandleBasicCancelAsync("consumer-tag");
            await consumer.HandleBasicCancelAsync("consumer-tag");

            Assert.Single(recorder.Cancellations);
            Assert.True(consumer.IsCancelledByBroker);
        }

        [Fact]
        public async Task RunsTheClientCancellationOfTheConsumer()
        {
            var consumer = new RabbitMqBrokerCancellableConsumer(new ChannelStub(), new CancellationRecorder().Record);
            var unregisteredTags = new List<string>();
            consumer.UnregisteredAsync += (_, consumerEventArgs) =>
            {
                unregisteredTags.AddRange(consumerEventArgs.ConsumerTags);
                return Task.CompletedTask;
            };
            await consumer.HandleBasicConsumeOkAsync("consumer-tag");

            await consumer.HandleBasicCancelAsync("consumer-tag");

            Assert.False(consumer.IsRunning);
            Assert.Equal(["consumer-tag"], unregisteredTags);
        }
    }

    public class HandleBasicCancelOkAsync
    {
        [Fact]
        public async Task DoesNotInvokeTheCallback()
        {
            var recorder = new CancellationRecorder();
            var consumer = new RabbitMqBrokerCancellableConsumer(new ChannelStub(), recorder.Record);
            await consumer.HandleBasicConsumeOkAsync("consumer-tag");

            await consumer.HandleBasicCancelOkAsync("consumer-tag");

            Assert.Empty(recorder.Cancellations);
            Assert.False(consumer.IsCancelledByBroker);
            Assert.False(consumer.IsRunning);
        }
    }

    public class HandleChannelShutdownAsync
    {
        [Fact]
        public async Task DoesNotInvokeTheCallback()
        {
            var recorder = new CancellationRecorder();
            var channel = new ChannelStub();
            var consumer = new RabbitMqBrokerCancellableConsumer(channel, recorder.Record);
            await consumer.HandleBasicConsumeOkAsync("consumer-tag");

            await consumer.HandleChannelShutdownAsync(channel, new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out"));

            Assert.Empty(recorder.Cancellations);
            Assert.False(consumer.IsCancelledByBroker);
            Assert.False(consumer.IsRunning);
        }
    }

    public class IsCancelledByBroker
    {
        [Fact]
        public async Task WhileConsuming_IsFalse()
        {
            var consumer = new RabbitMqBrokerCancellableConsumer(new ChannelStub(), new CancellationRecorder().Record);

            await consumer.HandleBasicConsumeOkAsync("consumer-tag");

            Assert.False(consumer.IsCancelledByBroker);
        }
    }

    private sealed class CancellationRecorder
    {
        public List<(RabbitMqBrokerCancellableConsumer Consumer, string ConsumerTag)> Cancellations { get; } = [];

        public Task Record(RabbitMqBrokerCancellableConsumer consumer, string consumerTag)
        {
            Cancellations.Add((consumer, consumerTag));

            return Task.CompletedTask;
        }
    }
}
