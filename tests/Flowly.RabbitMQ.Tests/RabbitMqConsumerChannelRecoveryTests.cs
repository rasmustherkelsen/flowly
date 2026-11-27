using Flowly.RabbitMQ.Tests.Fakes;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqConsumerChannelRecoveryTests
{
    public class OnChannelShutdown
    {
        [Fact]
        public async Task ClosedByBroker_ResumesConsumingOnANewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, [replacement], new RecordingLogger());
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(original.WasDisposed);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
            Assert.Same(replacement, recovery.Channel);
        }

        [Fact]
        public async Task ClosedByBroker_LogsTheBrokerReasonAsAnError()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, [replacement], logger);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("406") && entry.Message.Contains("delivery acknowledgement on channel 1 timed out"));
        }

        [Fact]
        public async Task ClosedByBroker_LogsWhenConsumptionHasResumed()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, [replacement], logger);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains("resumed"));
        }

        [Fact]
        public async Task ClosedByBroker_WhenOpeningTheChannelFails_RetriesAndLogsAWarning()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(
                    _ => ++attempts == 1 ? throw new InvalidOperationException("broker unreachable") : Task.FromResult<IChannel?>(replacement),
                    () => logger,
                    TimeSpan.FromMilliseconds(10)));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(2, attempts);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
        }

        [Fact]
        public async Task ClosedByApplication_DoesNotResume()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, [], logger, () => attempts++);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Application, 200, "Goodbye"));

            Assert.Equal(0, attempts);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task AfterStop_DoesNotResume()
        {
            var original = new ConsumingChannel("original-tag");
            var attempts = 0;
            var recovery = CreateRecovery(original, [], new RecordingLogger(), () => attempts++);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await recovery.Stop(CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());

            Assert.Equal(0, attempts);
        }

        [Fact]
        public async Task WhenTheConnectionIsClosed_LeavesRecoveryToTheClient()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(_ => Task.FromResult<IChannel?>(null), () => logger, TimeSpan.FromMilliseconds(10)));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(TimeSpan.FromSeconds(10));


            Assert.Same(original, recovery.Channel);
        }

        [Fact]
        public async Task WithoutRecoverySettings_DoesNothing()
        {
            var original = new ConsumingChannel("original-tag");
            var recovery = new RabbitMqConsumerChannelRecovery(original, "test-queue", null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());

            Assert.Same(original, recovery.Channel);
        }
    }

    public class Stop
    {
        [Fact]
        public async Task WhenTheChannelIsAlreadyClosed_DoesNotThrow()
        {
            var original = new ConsumingChannel("original-tag") { ThrowOnCancel = true };
            var recovery = new RabbitMqConsumerChannelRecovery(original, "test-queue", null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.Stop(CancellationToken.None);
        }
    }

    private static RabbitMqConsumerChannelRecovery CreateRecovery(ConsumingChannel original, ConsumingChannel[] replacements, RecordingLogger logger, Action? onReopen = null)
    {
        var queue = new Queue<ConsumingChannel>(replacements);

        return new RabbitMqConsumerChannelRecovery(
            original,
            "test-queue",
            new RabbitMqChannelRecoverySettings(
                _ =>
                {
                    onReopen?.Invoke();
                    return Task.FromResult<IChannel?>(queue.Dequeue());
                },
                () => logger,
                TimeSpan.FromMilliseconds(10)));
    }

    private static Task<string> StartConsuming(IChannel channel, CancellationToken cancellationToken)
        => ((ConsumingChannel)channel).Consume();

    private static ShutdownEventArgs BrokerClose()
        => new(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out");

    private sealed class ConsumingChannel(string consumerTag) : ChannelStub
    {
        public bool ThrowOnCancel { get; init; }

        public Task<string> Consume()
        {
            return Task.FromResult(consumerTag);
        }

        public override Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default)
            => ThrowOnCancel ? throw new global::RabbitMQ.Client.Exceptions.AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "closed")) : Task.CompletedTask;
    }
}
