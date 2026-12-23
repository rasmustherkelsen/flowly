using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Tests.BackgroundServices;

public class DeadLetterIngestionBackgroundServiceTests
{
    public class ExecuteAsync
    {
        [Fact]
        public async Task DuringALongReceiverOutage_LogsOneExceptionSparseRemindersAndRecovery()
        {
            using var cts = new CancellationTokenSource();
            const int failuresInTwelveMinutes = 12 * 60 / 5;
            var attempts = 0;
            var client = new ScriptedDeadLetterClient(
                onCreateReceiver: () =>
                {
                    if (++attempts <= failuresInTwelveMinutes)
                        throw new InvalidOperationException("broker unavailable");

                    return new ScriptedDeadLetterReceiver(() =>
                    {
                        cts.Cancel();

                        return [];
                    });
                });
            var fakeLogger = new FakeLogger<DeadLetterIngestionBackgroundService>();
            var deadLetterIngestionBackgroundService = new TestableIngestionService(
                new FakeMessageBusClientRegistry(client),
                new DeadLetterIngestionSettings("orders", "primary"),
                new StubBatchIngestor(() => true),
                fakeLogger)
            {
                TimeProvider = new VirtualTimeProvider()
            };

            await deadLetterIngestionBackgroundService.ExecuteAsync(cts.Token);

            var outageLogs = fakeLogger.Messages.Skip(1).ToList();
            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Warning, LogLevel.Information], outageLogs.Select(message => message.Level));
            Assert.Single(outageLogs, message => message.Exception is InvalidOperationException);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailure_EndsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var client = new ScriptedDeadLetterClient(
                onCreateReceiver: () =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("broker unavailable");
                });
            var fakeLogger = new FakeLogger<DeadLetterIngestionBackgroundService>();
            var deadLetterIngestionBackgroundService = new TestableIngestionService(
                new FakeMessageBusClientRegistry(client),
                new DeadLetterIngestionSettings("orders", "primary"),
                new StubBatchIngestor(() => true),
                fakeLogger)
            {
                TimeProvider = new VirtualTimeProvider()
            };

            await deadLetterIngestionBackgroundService.ExecuteAsync(cts.Token);

            Assert.DoesNotContain(fakeLogger.Messages, message => message.Level >= LogLevel.Warning);
        }

        [Fact]
        public async Task WhenBatchIngestionFails_DelaysAndRetriesWithoutRestartingReceiver()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var receiverCreations = 0;
            var ingestAttempts = 0;
            var client = new ScriptedDeadLetterClient(
                onCreateReceiver: () =>
                {
                    receiverCreations++;

                    return new ScriptedDeadLetterReceiver(() => [new FakeDeadLetterMessage { MessageId = "msg-1" }]);
                });
            var ingestor = new StubBatchIngestor(() =>
            {
                if (++ingestAttempts < 3)
                    return false;

                cts.Cancel();

                return true;
            });
            var deadLetterIngestionBackgroundService = new TestableIngestionService(
                new FakeMessageBusClientRegistry(client),
                new DeadLetterIngestionSettings("orders", "primary"),
                ingestor,
                new FakeLogger<DeadLetterIngestionBackgroundService>())
            {
                TimeProvider = virtualTimeProvider
            };

            await deadLetterIngestionBackgroundService.ExecuteAsync(cts.Token);

            Assert.Equal(1, receiverCreations);
            Assert.Equal(3, ingestAttempts);
            Assert.Equal(TimeSpan.FromSeconds(10), virtualTimeProvider.GetElapsedTime(0));
        }
    }

    private sealed class TestableIngestionService(
        IMessageBusClientRegistry clientRegistry,
        DeadLetterIngestionSettings settings,
        IDeadLetterBatchIngestor batchIngestor,
        ILogger<DeadLetterIngestionBackgroundService> logger)
        : DeadLetterIngestionBackgroundService(clientRegistry, settings, batchIngestor, logger)
    {
        public new Task ExecuteAsync(CancellationToken cancellationToken) => base.ExecuteAsync(cancellationToken);
    }

    private sealed class ScriptedDeadLetterClient(Func<IDeadLetterReceiver> onCreateReceiver) : IMessageBusClient
    {
        public string MessagingSystem => "fake";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotSupportedException();
        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotSupportedException();
        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => Task.FromResult(onCreateReceiver());
        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ScriptedDeadLetterReceiver(Func<IReadOnlyCollection<IDeadLetterMessage>> onReceive) : IDeadLetterReceiver
    {
        public Task<IReadOnlyCollection<IDeadLetterMessage>> ReceiveMessages(int maxMessages, TimeSpan maxWaitTime, CancellationToken cancellationToken = default)
            => Task.FromResult(onReceive());

        public Task CompleteMessage(IDeadLetterMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task AbandonMessage(IDeadLetterMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubBatchIngestor(Func<bool> onIngest) : IDeadLetterBatchIngestor
    {
        public Task<bool> IngestForQueue(IDeadLetterReceiver receiver, IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string queueName, CancellationToken cancellationToken)
            => Task.FromResult(onIngest());

        public Task<bool> IngestForEventSubscription(IDeadLetterReceiver receiver, IReadOnlyCollection<IDeadLetterMessage> messages, string providerName, string topicName, string subscriptionName, string displayName, CancellationToken cancellationToken)
            => Task.FromResult(onIngest());
    }
}
