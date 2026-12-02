using Flowly.RabbitMQ.Tests.Fakes;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqConsumerChannelRecoveryTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    public class OnChannelShutdown
    {
        [Fact]
        public async Task ClosedByBroker_ResumesConsumingOnANewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(original.WasDisposed);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
            Assert.Same(replacement, recovery.Channel);
        }

        [Fact]
        public async Task ClosedByBroker_LogsTheBrokerReasonAsAnError()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, new ConsumingChannel("replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("406") && entry.Message.Contains("delivery acknowledgement on channel 1 timed out"));
        }

        [Fact]
        public async Task ClosedByBroker_LogsWhenConsumptionHasResumed()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, new ConsumingChannel("replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains("resumed"));
        }

        [Fact]
        public async Task ClosedByBroker_WhenOpeningTheChannelFails_RetriesAndLogsAWarning()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(
                original,
                logger,
                _ => ++attempts == 1 ? throw new InvalidOperationException("broker unreachable") : Task.FromResult<IChannel?>(replacement));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(2, attempts);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
            Assert.Same(replacement, recovery.Channel);
        }

        [Fact]
        public async Task ClosedByBroker_WhenTheNewChannelIsClosedBeforeConsuming_ResumesOnAnotherChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var closedReplacement = new ConsumingChannel("closed-replacement-tag") { ConsumeException = new AlreadyClosedException(BrokerClose()) };
            await closedReplacement.RaiseChannelShutdown(BrokerClose());
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), closedReplacement, replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(closedReplacement.WasDisposed);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task ClosedByBroker_WhenTheNewChannelIsClosedRightAfterConsumingStarted_RecoversAgain()
        {
            var original = new ConsumingChannel("original-tag");
            var firstReplacement = new ConsumingChannel("first-replacement-tag") { CloseAfterConsuming = BrokerClose() };
            var secondReplacement = new ConsumingChannel("second-replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, firstReplacement, secondReplacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(firstReplacement.WasDisposed);
            Assert.Same(secondReplacement, recovery.Channel);
            Assert.Equal("second-replacement-tag", recovery.ConsumerTag);
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Error));
        }

        [Fact]
        public async Task ClosedByBroker_WhenTheNewChannelIsClosedWhileTheRecoveryChecksIt_RecoversAgain()
        {
            var original = new ConsumingChannel("original-tag");
            var firstReplacement = new ConsumingChannel("first-replacement-tag") { CloseWhenCheckedAfterConsuming = BrokerClose() };
            var secondReplacement = new ConsumingChannel("second-replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, firstReplacement, secondReplacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(firstReplacement.WasDisposed);
            Assert.Equal(1, secondReplacement.ConsumeCount);
            Assert.Same(secondReplacement, recovery.Channel);
            Assert.Equal("second-replacement-tag", recovery.ConsumerTag);
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Error));
            Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("while consumption was being resumed"));
        }

        [Fact]
        public async Task ClosedByTheApplication_DoesNotResume()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Application, 320, "CONNECTION_FORCED"));
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(0, attempts);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task ClosedByTheBrokerWithReplySuccess_DoesNotResume()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Peer, 200, "Goodbye"));
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(0, attempts);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task AfterStop_DoesNotResumeOrLog()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await recovery.Stop(CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(0, attempts);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task WhenTheConnectionIsClosed_LogsAWarningAndLeavesRecoveryToTheClient()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")), isConnectionOpen: false);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected Exception"));
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(0, attempts);
            Assert.Same(original, recovery.Channel);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("541"));
            Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Error || entry.Message.Contains("acknowledgement timeout"));
        }

        [Fact]
        public async Task WhenTheConnectionIsClosedAndResumingAfterConnectionLossIsEnabled_ResumesOnANewChannelOnceTheConnectionIsOpenAgain()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var attempts = 0;
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(_ => Task.FromResult<IChannel?>(++attempts < 3 ? null : replacement), () => false, () => new RecordingLogger(), TimeSpan.FromMilliseconds(10))
                {
                    ResumeAfterConnectionLoss = true
                });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected Exception"));
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(3, attempts);
            Assert.Same(replacement, recovery.Channel);
        }

        [Fact]
        public async Task WhenTheConnectionIsLostRightAfterAResumeAndResumingAfterConnectionLossIsEnabled_ResumesAgain()
        {
            var original = new ConsumingChannel("original-tag");
            var firstReplacement = new ConsumingChannel("first-replacement-tag") { CloseAfterConsuming = new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected Exception") };
            var secondReplacement = new ConsumingChannel("second-replacement-tag");
            var replacements = new Queue<ConsumingChannel>([firstReplacement, secondReplacement]);
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(_ => Task.FromResult<IChannel?>(replacements.Dequeue()), () => false, () => new RecordingLogger(), TimeSpan.FromMilliseconds(10))
                {
                    ResumeAfterConnectionLoss = true
                });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected Exception"));
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(firstReplacement.WasDisposed);
            Assert.Same(secondReplacement, recovery.Channel);
            Assert.Equal("second-replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhenTheConnectionIsLostRightAfterAResumeAndResumingAfterConnectionLossIsDisabled_LeavesRestoringToTheClient()
        {
            var original = new ConsumingChannel("original-tag");
            var firstReplacement = new ConsumingChannel("first-replacement-tag") { CloseAfterConsuming = new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected Exception") };
            var attempts = 0;
            var isConnectionOpen = true;
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(
                    _ =>
                    {
                        attempts++;
                        isConnectionOpen = false;
                        return Task.FromResult<IChannel?>(attempts == 1 ? firstReplacement : new ConsumingChannel("later-tag") { CloseAfterConsuming = BrokerClose() });
                    },
                    () => isConnectionOpen,
                    () => new RecordingLogger(),
                    TimeSpan.FromMilliseconds(10)));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(1, attempts);
            Assert.Same(firstReplacement, recovery.Channel);
        }

        [Fact]
        public async Task ClosedByBroker_WhenTheConnectionIsClosedAtTheFirstReopen_ResumesOnANewChannelOnceTheConnectionIsOpenAgain()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(++attempts < 3 ? null : replacement));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(3, attempts);
            Assert.True(original.WasDisposed);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task ClosedByBroker_WhileTheConnectionStaysClosed_LogsOneWarningForTheOutage()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(++attempts < 5 ? null : new ConsumingChannel("replacement-tag")));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(5, attempts);
            Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("connection consuming queue test-queue is closed"));
            Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("acknowledgement timeout"));
        }

        [Fact]
        public async Task ClosedByBroker_WhenTheConnectionClosesAgainAfterAFailedReopen_LogsAWarningForEachOutage()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(
                original,
                logger,
                _ => ++attempts switch
                {
                    1 or 2 or 4 or 5 => Task.FromResult<IChannel?>(null),
                    3 => throw new InvalidOperationException("broker unreachable"),
                    _ => Task.FromResult<IChannel?>(new ConsumingChannel("replacement-tag"))
                });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(6, attempts);
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("connection consuming queue test-queue is closed")));
        }

        [Fact]
        public async Task WhileTheRecoveryStartsConsumingOnTheNewChannel_DoesNotStartASecondRecovery()
        {
            var original = new ConsumingChannel("original-tag");
            var consumeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = new ConsumingChannel("replacement-tag") { ConsumeGate = consumeReleased.Task };
            var secondReplacement = new ConsumingChannel("second-replacement-tag");
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(Interlocked.Increment(ref attempts) == 1 ? replacement : secondReplacement));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.ConsumeStarted.WaitAsync(WaitLimit);
            var runningRecovery = recovery.RecoveryCompleted;

            await replacement.RaiseChannelShutdown(BrokerClose());
            consumeReleased.SetResult();
            await runningRecovery.WaitAsync(WaitLimit);

            Assert.Same(runningRecovery, recovery.RecoveryCompleted);
            Assert.Equal(2, attempts);
            Assert.Equal(1, secondReplacement.ConsumeCount);
            Assert.True(replacement.WasDisposed);
            Assert.Same(secondReplacement, recovery.Channel);
        }

        [Fact]
        public async Task ClosedByBroker_WhenClosingTheOldChannelFailsForAnotherReason_LogsAWarningDisposesItAndResumes()
        {
            var original = new ConsumingChannel("original-tag") { CloseException = new TimeoutException("close timed out") };
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(original.WasDisposed);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Releasing the channel of queue test-queue"));
        }

        [Fact]
        public async Task ClosedByBroker_WhenDisposingTheOldChannelFails_LogsAWarningAndResumes()
        {
            var original = new ConsumingChannel("original-tag") { DisposeException = new InvalidOperationException("dispose failed") };
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(1, original.DisposeCount);
            Assert.Same(replacement, recovery.Channel);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Releasing the channel of queue test-queue"));
        }

        [Fact]
        public async Task ClosedByBrokerWhileDisposing_DoesNotTouchTheDisposedChannelOrLog()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var connectionChecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(
                    _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")),
                    () =>
                    {
                        connectionChecked.SetResult();
                        return disposed.Task.Wait(WaitLimit);
                    },
                    () => logger,
                    TimeSpan.FromMilliseconds(10)));
            await recovery.Start(StartConsuming, CancellationToken.None);
            var shutdown = Task.Run(() => original.RaiseChannelShutdown(BrokerClose()));
            await connectionChecked.Task.WaitAsync(WaitLimit);

            await recovery.DisposeAsync().AsTask().WaitAsync(WaitLimit);
            disposed.SetResult();
            await shutdown.WaitAsync(WaitLimit);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(0, attempts);
            Assert.Equal(1, original.CloseCount);
            Assert.Equal(1, original.DisposeCount);
            Assert.Null(recovery.Channel);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task ClosedByBroker_WhenTheConnectionIsClosedAtTheFirstReopen_DiscardsTheOldChannelBeforeConsumingOnTheNewOne()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var originalDiscardedDuringTheOutage = false;
            var attempts = 0;
            var recovery = CreateRecovery(
                original,
                new RecordingLogger(),
                _ =>
                {
                    if (++attempts > 1)
                        return Task.FromResult<IChannel?>(replacement);

                    originalDiscardedDuringTheOutage = original.WasClosed && original.WasDisposed && replacement.ConsumeCount == 0;
                    original.DeliverRestoredMessage();

                    return Task.FromResult<IChannel?>(null);
                });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            original.DeliverRestoredMessage();
            replacement.DeliverRestoredMessage();

            Assert.True(originalDiscardedDuringTheOutage);
            Assert.Equal(0, original.Deliveries);
            Assert.Equal(1, replacement.Deliveries);
            Assert.Equal(1, original.CloseCount);
            Assert.Equal(1, original.DisposeCount);
            Assert.Same(replacement, recovery.Channel);
        }

        [Fact]
        public async Task ClosedByBroker_WhenClosingTheOldChannelReportsItAlreadyClosed_DisposesItAndResumes()
        {
            var original = new ConsumingChannel("original-tag") { CloseException = new AlreadyClosedException(BrokerClose()) };
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.True(original.WasDisposed);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Debug && entry.Message.Contains("already closed"));
            Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Warning);
        }

        [Fact]
        public async Task WhileResumingOnAQueueThatIsGone_LogsTheBrokerReasonWithoutTheAcknowledgementTimeoutAndWarnsForEachRetry()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(
                original,
                logger,
                new ConsumingChannel("first-refused-tag") { ConsumeRefusal = QueueNotFound() },
                new ConsumingChannel("second-refused-tag") { ConsumeRefusal = QueueNotFound() },
                new ConsumingChannel("replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Single(logger.Entries, entry => entry.Message.Contains("acknowledgement timeout"));
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Error && entry.Message.Contains("404 NOT_FOUND - no queue 'test-queue'")));
            Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("404") && entry.Message.Contains("acknowledgement timeout"));
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Resuming consumption of queue test-queue failed and is retried")));
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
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

        [Fact]
        public async Task ClosedByBrokerOnEveryConsume_WaitsTheRetryDelayBetweenAttempts()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("replacement-tag") { CloseAfterConsuming = BrokerClose() });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay - TimeSpan.FromMilliseconds(1));

            Assert.Equal(1, attempts.Count);

            time.Advance(TimeSpan.FromMilliseconds(1));
            await attempts.WhenReached(2).WaitAsync(WaitLimit);
            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.Equal(2, attempts.Count);
        }

        [Fact]
        public async Task ClosedByBrokerWithinTheWindowAfterAResume_WaitsTheRetryDelayAndLogsAWarning()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("replacement-tag"), logger);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            time.Advance(RabbitMqChannelRecoverySettings.RecentResumeWindow - TimeSpan.FromMilliseconds(1));

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);

            Assert.Equal(1, attempts.Count);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("was lost again"));

            time.Advance(RecoveryRetryDelay);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(2, attempts.Count);
        }

        [Fact]
        public async Task ClosedByBrokerAfterAHealthyPeriod_ResumesImmediately()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            time.Advance(RabbitMqChannelRecoverySettings.RecentResumeWindow);

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(2, attempts.Count);
            Assert.Equal(0, time.ActiveTimers);
        }

        [Fact]
        public async Task StoppedWhileWaitingAfterARecentResume_EndsWithoutAnotherAttempt()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("replacement-tag") { CloseAfterConsuming = BrokerClose() });
            await recovery.Start(StartConsuming, CancellationToken.None);
            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);

            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(1, attempts.Count);
        }

        [Fact]
        public async Task OnAQueueThatIsGone_DoublesTheRetryDelayAfterEachFailedAttempt()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("refused-tag") { ConsumeRefusal = QueueNotFound() });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(QueueNotFound());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay);
            await time.WhenTimerArmed(RecoveryRetryDelay * 2).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay * 2 - TimeSpan.FromMilliseconds(1));

            Assert.Equal(2, attempts.Count);

            time.Advance(TimeSpan.FromMilliseconds(1));
            await time.WhenTimerArmed(RecoveryRetryDelay * 4).WaitAsync(WaitLimit);
            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.Equal(3, attempts.Count);
        }

        [Fact]
        public async Task OnAQueueThatIsGone_StopsDoublingTheRetryDelayAtTheMaximum()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("refused-tag") { ConsumeRefusal = QueueNotFound() }, logger);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(QueueNotFound());

            foreach (var seconds in new[] { 5, 10, 20, 40, 80, 160, 300 })
            {
                await time.WhenTimerArmed(TimeSpan.FromSeconds(seconds)).WaitAsync(WaitLimit);
                time.Advance(TimeSpan.FromSeconds(seconds));
            }

            await time.WhenTimerArmed(RabbitMqChannelRecoverySettings.DefaultMaxRetryDelay).WaitAsync(WaitLimit);
            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.Equal(8, attempts.Count);
            Assert.Contains(
                logger.Entries,
                entry => entry.Level == LogLevel.Warning && entry.Message.Contains("is retried after 00:05:00; the delay doubles after each failed attempt, up to 00:05:00"));
        }

        [Fact]
        public async Task ClosedByBrokerAgainWithinTheWindowAfterEachResume_DoublesTheWaitBeforeEachResume()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => new ConsumingChannel("replacement-tag") { CloseAfterConsuming = BrokerClose() });
            await recovery.Start(StartConsuming, CancellationToken.None);

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay);
            await time.WhenTimerArmed(RecoveryRetryDelay * 2).WaitAsync(WaitLimit);
            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.Equal(2, attempts.Count);
        }

        [Fact]
        public async Task ClosedByBrokerAfterAHealthyPeriodFollowingFailedAttempts_StartsAgainFromTheRetryDelay()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var replacements = new Queue<ConsumingChannel>(
            [
                new ConsumingChannel("first-refused-tag") { ConsumeRefusal = QueueNotFound() },
                new ConsumingChannel("second-refused-tag") { ConsumeRefusal = QueueNotFound() },
                new ConsumingChannel("replacement-tag"),
                new ConsumingChannel("third-refused-tag") { ConsumeRefusal = QueueNotFound() }
            ]);
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => replacements.Dequeue());
            await recovery.Start(StartConsuming, CancellationToken.None);
            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(QueueNotFound());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay);
            await time.WhenTimerArmed(RecoveryRetryDelay * 2).WaitAsync(WaitLimit);
            time.Advance(RecoveryRetryDelay * 2);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            time.Advance(RabbitMqChannelRecoverySettings.RecentResumeWindow);

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());
            await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);
            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.Equal(4, attempts.Count);
        }

        [Fact]
        public async Task WhileTheConnectionIsClosed_RetriesAtTheRetryDelayWithoutDoublingIt()
        {
            var time = new ManualTimeProvider();
            var attempts = new AttemptCounter();
            var recovery = CreateRecovery(new ConsumingChannel("original-tag"), time, attempts, () => null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await ((ConsumingChannel)recovery.Channel!).RaiseChannelShutdown(BrokerClose());

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await attempts.WhenReached(attempt).WaitAsync(WaitLimit);
                await time.WhenTimerArmed(RecoveryRetryDelay).WaitAsync(WaitLimit);
                time.Advance(RecoveryRetryDelay);
            }

            await attempts.WhenReached(4).WaitAsync(WaitLimit);
            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.Equal(4, attempts.Count);
        }
    }

    public class OnConsumerCancelledByBroker
    {
        [Fact]
        public async Task OnAnOpenChannel_DiscardsTheChannelAndConsumesOnANewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(1, original.ConsumeCount);
            Assert.True(original.WasClosed);
            Assert.True(original.WasDisposed);
            Assert.Equal(1, replacement.ConsumeCount);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task OnAnOpenChannel_LeavesNoRecordedConsumerOnTheCancelledChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Empty(original.RecordedConsumerTags);
            Assert.False(original.IsOpen);
            Assert.Equal(["replacement-tag"], replacement.RecordedConsumerTags);
        }

        [Fact]
        public async Task OnAnOpenChannel_WhenConsumingOnTheNewChannelFails_DiscardsItAndConsumesOnAnotherNewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var failingReplacement = new ConsumingChannel("failing-replacement-tag") { ConsumeException = new InvalidOperationException("consume refused") };
            var replacement = new ConsumingChannel("replacement-tag");
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(++attempts == 1 ? failingReplacement : replacement));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(2, attempts);
            Assert.Equal(1, original.ConsumeCount);
            Assert.True(original.WasDisposed);
            Assert.True(failingReplacement.WasClosed);
            Assert.True(failingReplacement.WasDisposed);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task OnAnOpenChannel_LogsAnErrorWithTheConsumerTag()
        {
            var original = new ConsumingChannel("original-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, new ConsumingChannel("replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("cancelled consumer original-tag of queue test-queue"));
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains("resumed on a new channel"));
        }

        [Fact]
        public async Task AfterTheChannelWasClosed_ResumesConsumingOnANewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Application, 200, "Goodbye"));

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(1, original.ConsumeCount);
            Assert.True(original.WasDisposed);
            Assert.Same(replacement, recovery.Channel);
            Assert.Equal("replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhileTheRecoveryStartsConsumingOnTheNewChannel_DoesNotStartASecondRecovery()
        {
            var original = new ConsumingChannel("original-tag");
            var consumeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = new ConsumingChannel("replacement-tag") { ConsumeGate = consumeReleased.Task };
            var secondReplacement = new ConsumingChannel("second-replacement-tag");
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(Interlocked.Increment(ref attempts) == 1 ? replacement : secondReplacement));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.ConsumeStarted.WaitAsync(WaitLimit);
            var runningRecovery = recovery.RecoveryCompleted;

            await replacement.RaiseConsumerCancelledByBroker();
            consumeReleased.SetResult();
            await runningRecovery.WaitAsync(WaitLimit);

            Assert.Same(runningRecovery, recovery.RecoveryCompleted);
            Assert.Equal(2, attempts);
            Assert.Equal(1, replacement.ConsumeCount);
            Assert.True(replacement.WasDisposed);
            Assert.Equal(1, secondReplacement.ConsumeCount);
            Assert.Same(secondReplacement, recovery.Channel);
            Assert.Equal("second-replacement-tag", recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhileTheRecoveryStartsConsumingOnTheNewChannel_LogsTheConsumerTagWithoutTheAcknowledgementTimeout()
        {
            var original = new ConsumingChannel("original-tag");
            var consumeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = new ConsumingChannel("replacement-tag") { ConsumeGate = consumeReleased.Task };
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, replacement, new ConsumingChannel("second-replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.ConsumeStarted.WaitAsync(WaitLimit);

            await replacement.RaiseConsumerCancelledByBroker();
            consumeReleased.SetResult();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Single(logger.Entries, entry => entry.Message.Contains("acknowledgement timeout"));
            Assert.Contains(
                logger.Entries,
                entry => entry.Level == LogLevel.Error && entry.Message.Contains("cancelled consumer replacement-tag of queue test-queue while consumption was being resumed"));
        }

        [Fact]
        public async Task ForAConsumerThatWasReplaced_DoesNotResumeOrLog()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            var completedRecovery = recovery.RecoveryCompleted;

            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Same(completedRecovery, recovery.RecoveryCompleted);
            Assert.Equal(1, replacement.ConsumeCount);
            Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("cancelled consumer"));
        }

        [Fact]
        public async Task WithoutRecoverySettings_DoesNothing()
        {
            var original = new ConsumingChannel("original-tag");
            var recovery = new RabbitMqConsumerChannelRecovery(original, "test-queue", null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await original.RaiseConsumerCancelledByBroker();

            Assert.Equal(1, original.ConsumeCount);
            Assert.Same(original, recovery.Channel);
        }
    }

    public class Stop
    {
        [Fact]
        public async Task WhenTheBrokerCancelsTheConsumerWhileStopping_DoesNotResumeOrLog()
        {
            var original = new ConsumingChannel("original-tag") { CancelledByBrokerWhileCancelling = true };
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.Stop(CancellationToken.None);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(["original-tag"], original.CancelledTags);
            Assert.Equal(0, attempts);
            Assert.Equal(1, original.ConsumeCount);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task WhenTheChannelIsAlreadyClosed_DoesNotThrow()
        {
            var original = new ConsumingChannel("original-tag") { CancelException = new AlreadyClosedException(BrokerClose()) };
            var recovery = new RabbitMqConsumerChannelRecovery(original, "test-queue", null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.Stop(CancellationToken.None);

            Assert.Null(recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhenTheChannelClosesDuringTheCancel_DoesNotThrow()
        {
            var original = new ConsumingChannel("original-tag") { CancelException = new OperationInterruptedException(BrokerClose()) };
            var recovery = new RabbitMqConsumerChannelRecovery(original, "test-queue", null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.Stop(CancellationToken.None);

            Assert.Null(recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhenTheCancelFailsForAnotherReason_Throws()
        {
            var original = new ConsumingChannel("original-tag") { CancelException = new InvalidOperationException("unexpected") };
            var recovery = new RabbitMqConsumerChannelRecovery(original, "test-queue", null);
            await recovery.Start(StartConsuming, CancellationToken.None);

            await Assert.ThrowsAsync<InvalidOperationException>(() => recovery.Stop(CancellationToken.None));
        }

        [Fact]
        public async Task AfterRecovery_CancelsTheConsumerOnTheNewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            await recovery.Stop(CancellationToken.None);

            Assert.Equal(["replacement-tag"], replacement.CancelledTags);
            Assert.Empty(original.CancelledTags);
        }

        [Fact]
        public async Task AfterABrokerCancelRecovery_CancelsTheConsumerOnTheNewChannelOnly()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseConsumerCancelledByBroker();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            await recovery.Stop(CancellationToken.None);

            Assert.Equal(["replacement-tag"], replacement.CancelledTags);
            Assert.Empty(original.CancelledTags);
            Assert.Null(recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhileTheChannelIsBeingReopened_ClosesTheReopenedChannelWithoutConsuming()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var reopenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reopenReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recovery = CreateRecovery(
                original,
                new RecordingLogger(),
                async _ =>
                {
                    reopenStarted.SetResult();
                    await reopenReleased.Task;
                    return replacement;
                });
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await reopenStarted.Task.WaitAsync(WaitLimit);

            var stopping = recovery.Stop(CancellationToken.None);
            reopenReleased.SetResult();
            await stopping.WaitAsync(WaitLimit);

            Assert.Equal(0, replacement.ConsumeCount);
            Assert.True(replacement.WasClosed);
            Assert.True(replacement.WasDisposed);
            Assert.True(original.WasDisposed);
            Assert.Null(recovery.Channel);
        }

        [Fact]
        public async Task WhileConsumingIsStartingOnTheNewChannel_ClosesTheNewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var consumeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = new ConsumingChannel("replacement-tag") { ConsumeGate = consumeReleased.Task };
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await replacement.ConsumeStarted.WaitAsync(WaitLimit);

            var stopping = recovery.Stop(CancellationToken.None);
            consumeReleased.SetResult();
            await stopping.WaitAsync(WaitLimit);

            Assert.True(replacement.WasClosed);
            Assert.True(replacement.WasDisposed);
            Assert.True(original.WasDisposed);
            Assert.Null(recovery.Channel);
            Assert.Null(recovery.ConsumerTag);
        }

        [Fact]
        public async Task WhileWaitingToRetry_EndsTheRecovery()
        {
            var original = new ConsumingChannel("original-tag");
            var firstAttemptFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            var recovery = new RabbitMqConsumerChannelRecovery(
                original,
                "test-queue",
                new RabbitMqChannelRecoverySettings(
                    _ =>
                    {
                        attempts++;
                        firstAttemptFailed.TrySetResult();
                        throw new InvalidOperationException("broker unreachable");
                    },
                    () => true,
                    () => new RecordingLogger(),
                    TimeSpan.FromHours(1)));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await firstAttemptFailed.Task.WaitAsync(WaitLimit);

            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.True(recovery.RecoveryCompleted.IsCompleted);
            Assert.Equal(1, attempts);
        }

        [Fact]
        public async Task WhileWaitingForTheConnection_StopsRetryingWithoutTouchingTheDiscardedChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var firstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            var recovery = CreateRecoveryWaitingForTheConnection(original, firstAttempt, () => attempts++);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await firstAttempt.Task.WaitAsync(WaitLimit);

            await recovery.Stop(CancellationToken.None).WaitAsync(WaitLimit);

            Assert.True(recovery.RecoveryCompleted.IsCompleted);
            Assert.Equal(1, attempts);
            Assert.Empty(original.CancelledTags);
            Assert.Equal(1, original.CloseCount);
            Assert.Equal(1, original.DisposeCount);
            Assert.Null(recovery.Channel);
            Assert.Null(recovery.ConsumerTag);
        }

        [Fact]
        public async Task WithACancelledToken_WhileTheBrokerClosedChannelIsBeingReleased_ReturnsWithoutWaitingForTheRelease()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var original = new ConsumingChannel("original-tag") { CloseGate = release.Task };
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await original.CloseStarted.WaitAsync(WaitLimit);

            await recovery.Stop(new CancellationToken(true)).WaitAsync(WaitLimit);

            Assert.Equal(0, original.CloseCount);
            Assert.Equal(0, attempts);
            release.SetResult();
        }

        [Fact]
        public async Task WithACancelledToken_WhileTheBrokerClosedChannelIsBeingReleased_ClosesAndDisposesItOnceWhenTheReleaseEnds()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var original = new ConsumingChannel("original-tag") { CloseGate = release.Task };
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await original.CloseStarted.WaitAsync(WaitLimit);
            await recovery.Stop(new CancellationToken(true)).WaitAsync(WaitLimit);

            release.SetResult();
            await original.Disposed.WaitAsync(WaitLimit);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(1, original.CloseCount);
            Assert.Equal(1, original.DisposeCount);
            Assert.Equal(0, attempts);
            Assert.Null(recovery.Channel);
        }

        [Fact]
        public async Task WithACancelledToken_WhileTheBrokerClosedChannelIsBeingReleased_LogsThatTheReleaseGoesOnInTheBackground()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var original = new ConsumingChannel("original-tag") { CloseGate = release.Task };
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(original, logger, new ConsumingChannel("replacement-tag"));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await original.CloseStarted.WaitAsync(WaitLimit);

            await recovery.Stop(new CancellationToken(true)).WaitAsync(WaitLimit);
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("closed and disposed in the background"));
            release.SetResult();
        }

        [Fact]
        public async Task WithACancelledToken_WhileReopeningIgnoresTheStop_ReturnsAndLogsAWarning()
        {
            var original = new ConsumingChannel("original-tag");
            var reopenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reopenReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = new ConsumingChannel("replacement-tag");
            var logger = new RecordingLogger();
            var recovery = CreateRecovery(
                original,
                logger,
                async _ =>
                {
                    reopenStarted.SetResult();
                    await reopenReleased.Task;
                    return replacement;
                });
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await reopenStarted.Task.WaitAsync(WaitLimit);

            await recovery.Stop(new CancellationToken(true)).WaitAsync(WaitLimit);

            Assert.False(recovery.RecoveryCompleted.IsCompleted);
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Stopping the consumer of queue test-queue was cancelled"));
            reopenReleased.SetResult();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);
            Assert.Equal(0, replacement.ConsumeCount);
            Assert.True(replacement.WasDisposed);
        }

        [Fact]
        public async Task WithACancelledToken_WithoutARecovery_LeavesTheConsumerForDisposeAndDoesNotThrow()
        {
            var original = new ConsumingChannel("original-tag");
            var recovery = CreateRecovery(original, new RecordingLogger());
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.Stop(new CancellationToken(true));
            await recovery.DisposeAsync();

            Assert.Equal(["original-tag"], original.CancelledTags);
            Assert.True(original.WasDisposed);
            Assert.Null(recovery.Channel);
        }
    }

    public class DisposeAsync
    {
        [Fact]
        public async Task AfterAStopThatLeftTheBrokerClosedChannelBeingReleased_LeavesNoConsumer()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var original = new ConsumingChannel("original-tag") { CloseGate = release.Task };
            var attempts = 0;
            var recovery = CreateRecovery(original, new RecordingLogger(), _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await original.CloseStarted.WaitAsync(WaitLimit);
            await recovery.Stop(new CancellationToken(true)).WaitAsync(WaitLimit);

            await recovery.DisposeAsync().AsTask().WaitAsync(WaitLimit);
            release.SetResult();
            await original.Disposed.WaitAsync(WaitLimit);

            Assert.Null(recovery.Channel);
            Assert.Null(recovery.ConsumerTag);
            Assert.Equal(0, attempts);
            Assert.Empty(original.RecordedConsumerTags);
            Assert.Empty(original.CancelledTags);
            Assert.Equal(1, original.CloseCount);
            Assert.Equal(1, original.DisposeCount);
        }

        [Fact]
        public async Task WhenTheBrokerCancelsTheConsumerWhileDisposing_DoesNotResumeOrLog()
        {
            var original = new ConsumingChannel("original-tag") { CancelledByBrokerWhileCancelling = true };
            var logger = new RecordingLogger();
            var attempts = 0;
            var recovery = CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(new ConsumingChannel($"tag-{++attempts}")));
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.DisposeAsync();
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            Assert.Equal(["original-tag"], original.CancelledTags);
            Assert.Equal(0, attempts);
            Assert.Equal(1, original.ConsumeCount);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task AfterStart_ClosesTheChannelAndLeavesNoChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var recovery = CreateRecovery(original, new RecordingLogger());
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.DisposeAsync();

            Assert.Equal(["original-tag"], original.CancelledTags);
            Assert.True(original.WasDisposed);
            Assert.Null(recovery.Channel);
        }

        [Fact]
        public async Task WhenDisposingTheChannelFails_DoesNotThrow()
        {
            var original = new ConsumingChannel("original-tag") { DisposeException = new InvalidOperationException("dispose failed") };
            var recovery = CreateRecovery(original, new RecordingLogger());
            await recovery.Start(StartConsuming, CancellationToken.None);

            await recovery.DisposeAsync();

            Assert.Equal(1, original.DisposeCount);
            Assert.Null(recovery.Channel);
        }

        [Fact]
        public async Task AfterDisposingTheBrokerClosedChannelFailed_StopsAndDisposesWithoutThrowing()
        {
            var original = new ConsumingChannel("original-tag") { DisposeException = new InvalidOperationException("dispose failed") };
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            await recovery.Stop(CancellationToken.None);
            await recovery.DisposeAsync();

            Assert.Equal(1, original.DisposeCount);
            Assert.Equal(["replacement-tag"], replacement.CancelledTags);
            Assert.True(replacement.WasDisposed);
            Assert.Null(recovery.Channel);
        }

        [Fact]
        public async Task AfterRecovery_ClosesTheNewChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var recovery = CreateRecovery(original, new RecordingLogger(), replacement);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await recovery.RecoveryCompleted.WaitAsync(WaitLimit);

            await recovery.DisposeAsync();

            Assert.Equal(["replacement-tag"], replacement.CancelledTags);
            Assert.True(replacement.WasClosed);
            Assert.True(replacement.WasDisposed);
        }

        [Fact]
        public async Task WhileTheChannelIsBeingReopened_ClosesBothChannels()
        {
            var original = new ConsumingChannel("original-tag");
            var replacement = new ConsumingChannel("replacement-tag");
            var reopenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reopenReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recovery = CreateRecovery(
                original,
                new RecordingLogger(),
                async _ =>
                {
                    reopenStarted.SetResult();
                    await reopenReleased.Task;
                    return replacement;
                });
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await reopenStarted.Task.WaitAsync(WaitLimit);

            var disposing = recovery.DisposeAsync().AsTask();
            reopenReleased.SetResult();
            await disposing.WaitAsync(WaitLimit);

            Assert.True(replacement.WasDisposed);
            Assert.True(original.WasDisposed);
        }

        [Fact]
        public async Task WhileWaitingForTheConnectionAfterTheOldChannelWasDiscarded_DoesNotTouchTheDiscardedChannel()
        {
            var original = new ConsumingChannel("original-tag");
            var firstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            var recovery = CreateRecoveryWaitingForTheConnection(original, firstAttempt, () => attempts++);
            await recovery.Start(StartConsuming, CancellationToken.None);
            await original.RaiseChannelShutdown(BrokerClose());
            await firstAttempt.Task.WaitAsync(WaitLimit);

            await recovery.DisposeAsync().AsTask().WaitAsync(WaitLimit);

            Assert.Equal(1, attempts);
            Assert.Empty(original.CancelledTags);
            Assert.Equal(1, original.CloseCount);
            Assert.Equal(1, original.DisposeCount);
        }
    }

    private static RabbitMqConsumerChannelRecovery CreateRecovery(ConsumingChannel original, RecordingLogger logger, params ConsumingChannel[] replacements)
    {
        var queue = new Queue<ConsumingChannel>(replacements);

        return CreateRecovery(original, logger, _ => Task.FromResult<IChannel?>(queue.Dequeue()));
    }

    private static RabbitMqConsumerChannelRecovery CreateRecovery(
        ConsumingChannel original,
        RecordingLogger logger,
        Func<CancellationToken, Task<IChannel?>> reopenChannel,
        bool isConnectionOpen = true)
        => new(original, "test-queue", new RabbitMqChannelRecoverySettings(reopenChannel, () => isConnectionOpen, () => logger, TimeSpan.FromMilliseconds(10)));

    private static readonly TimeSpan RecoveryRetryDelay = TimeSpan.FromSeconds(5);

    private static RabbitMqConsumerChannelRecovery CreateRecovery(
        ConsumingChannel original,
        ManualTimeProvider time,
        AttemptCounter attempts,
        Func<ConsumingChannel?> createReplacement,
        RecordingLogger? logger = null)
        => new(
            original,
            "test-queue",
            new RabbitMqChannelRecoverySettings(
                _ =>
                {
                    attempts.Increment();
                    return Task.FromResult<IChannel?>(createReplacement());
                },
                () => true,
                () => logger ?? new RecordingLogger(),
                RecoveryRetryDelay) { TimeProvider = time });

    private static RabbitMqConsumerChannelRecovery CreateRecoveryWaitingForTheConnection(ConsumingChannel original, TaskCompletionSource firstAttempt, Action countAttempt)
        => new(
            original,
            "test-queue",
            new RabbitMqChannelRecoverySettings(
                _ =>
                {
                    countAttempt();
                    firstAttempt.TrySetResult();
                    return Task.FromResult<IChannel?>(null);
                },
                () => true,
                () => new RecordingLogger(),
                TimeSpan.FromHours(1)));

    private static Task<string> StartConsuming(IChannel channel, AsyncEventingBasicConsumer consumer, CancellationToken cancellationToken)
        => ((ConsumingChannel)channel).Consume(consumer);

    private static ShutdownEventArgs BrokerClose()
        => new(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out");

    private static ShutdownEventArgs QueueNotFound()
        => new(ShutdownInitiator.Peer, 404, "NOT_FOUND - no queue 'test-queue' in vhost '/'");

    private sealed class AttemptCounter
    {
        private readonly Lock _lock = new();
        private readonly List<(int Count, TaskCompletionSource Reached)> _waiters = [];
        private int _count;

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _count;
                }
            }
        }

        public void Increment()
        {
            List<TaskCompletionSource> reached;

            lock (_lock)
            {
                _count++;
                reached = _waiters.Where(waiter => waiter.Count <= _count).Select(waiter => waiter.Reached).ToList();
                _waiters.RemoveAll(waiter => waiter.Count <= _count);
            }

            foreach (var waiter in reached)
            {
                waiter.TrySetResult();
            }
        }

        public Task WhenReached(int count)
        {
            lock (_lock)
            {
                if (_count >= count) return Task.CompletedTask;

                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, reached));

                return reached.Task;
            }
        }
    }

    private sealed class ConsumingChannel(string consumerTag) : ChannelStub
    {
        private readonly TaskCompletionSource _consumeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task? CloseGate { get; init; }

        public Task CloseStarted => _closeStarted.Task;

        public Task Disposed => _disposed.Task;

        public Exception? CancelException { get; init; }

        public Exception? ConsumeException { get; init; }

        public Exception? CloseException { get; init; }

        public Exception? DisposeException { get; init; }

        public Task? ConsumeGate { get; init; }

        public ShutdownEventArgs? CloseAfterConsuming { get; init; }

        public ShutdownEventArgs? ConsumeRefusal { get; init; }

        public ShutdownEventArgs? CloseWhenCheckedAfterConsuming { get; init; }

        public override bool IsClosed
        {
            get
            {
                if (CloseWhenCheckedAfterConsuming is not null && ConsumeCount > 0 && CloseReason is null)
                    RaiseChannelShutdown(CloseWhenCheckedAfterConsuming).GetAwaiter().GetResult();

                return base.IsClosed;
            }
        }

        public bool CancelledByBrokerWhileCancelling { get; init; }

        public int ConsumeCount { get; private set; }

        public int CloseCount { get; private set; }

        public int DisposeCount { get; private set; }

        public int Deliveries { get; private set; }

        public List<string> CancelledTags { get; } = [];

        public List<string> RecordedConsumerTags { get; } = [];

        public Task ConsumeStarted => _consumeStarted.Task;

        private AsyncEventingBasicConsumer? Consumer { get; set; }

        public async Task<string> Consume(AsyncEventingBasicConsumer consumer)
        {
            Consumer = consumer;
            ConsumeCount++;
            _consumeStarted.TrySetResult();

            if (ConsumeException is not null)
                throw ConsumeException;

            if (ConsumeRefusal is not null)
            {
                await RaiseChannelShutdown(ConsumeRefusal);
                throw new OperationInterruptedException(ConsumeRefusal);
            }

            if (ConsumeGate is not null)
                await ConsumeGate;

            RecordedConsumerTags.Add(consumerTag);

            if (CloseAfterConsuming is not null)
                await RaiseChannelShutdown(CloseAfterConsuming);

            return consumerTag;
        }

        public Task RaiseConsumerCancelledByBroker() => Consumer!.HandleBasicCancelAsync(consumerTag);

        public void DeliverRestoredMessage()
        {
            if (IsRecordedConsumer)
                Deliveries++;
        }

        public override async Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(WasDisposed, this);

            if (CancelException is not null)
                throw CancelException;

            CancelledTags.Add(consumerTag);
            RecordedConsumerTags.Remove(consumerTag);

            if (CancelledByBrokerWhileCancelling)
                await RaiseConsumerCancelledByBroker();
        }

        public override async Task CloseAsync(ushort replyCode, string replyText, bool abort, CancellationToken cancellationToken = default)
        {
            _closeStarted.TrySetResult();

            if (CloseGate is not null)
                await CloseGate;

            CloseCount++;
            ObjectDisposedException.ThrowIf(WasDisposed, this);
            RecordedConsumerTags.Clear();
            await base.CloseAsync(replyCode, replyText, abort, cancellationToken);

            if (CloseReason is null)
                await RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Application, replyCode, replyText));

            if (CloseException is not null)
                throw CloseException;
        }

        public override async ValueTask DisposeAsync()
        {
            DisposeCount++;
            RecordedConsumerTags.Clear();
            await base.DisposeAsync();
            _disposed.TrySetResult();

            if (DisposeException is not null)
                throw DisposeException;
        }

        private bool IsRecordedConsumer => RecordedConsumerTags.Count > 0;
    }
}
