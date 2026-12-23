using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Tests.BackgroundServices;

public class EventSubscriptionDeadLetterIngestionBackgroundServiceTests
{
    public class ExecuteAsync
    {
        [Fact]
        public async Task DuringALongReceiverOutage_LogsOneExceptionSparseRemindersAndRecovery()
        {
            using var cts = new CancellationTokenSource();
            const int failuresInTwelveMinutes = 12 * 60 / 5;
            var attempts = 0;
            var client = new ScriptedEventDeadLetterClient(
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
            var fakeLogger = new FakeLogger<EventSubscriptionDeadLetterIngestionBackgroundService>();
            var eventSubscriptionDeadLetterIngestionBackgroundService = new TestableEventIngestionService(
                new FakeMessageBusClientRegistry(client),
                new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "primary"),
                new StubBatchIngestor(() => true),
                fakeLogger)
            {
                TimeProvider = new VirtualTimeProvider()
            };

            await eventSubscriptionDeadLetterIngestionBackgroundService.ExecuteAsync(cts.Token);

            var outageLogs = fakeLogger.Messages.Skip(1).ToList();
            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Warning, LogLevel.Information], outageLogs.Select(message => message.Level));
            Assert.Single(outageLogs, message => message.Exception is InvalidOperationException);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailure_EndsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var client = new ScriptedEventDeadLetterClient(
                onCreateReceiver: () =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("broker unavailable");
                });
            var fakeLogger = new FakeLogger<EventSubscriptionDeadLetterIngestionBackgroundService>();
            var eventSubscriptionDeadLetterIngestionBackgroundService = new TestableEventIngestionService(
                new FakeMessageBusClientRegistry(client),
                new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "primary"),
                new StubBatchIngestor(() => true),
                fakeLogger)
            {
                TimeProvider = new VirtualTimeProvider()
            };

            await eventSubscriptionDeadLetterIngestionBackgroundService.ExecuteAsync(cts.Token);

            Assert.DoesNotContain(fakeLogger.Messages, message => message.Level >= LogLevel.Warning);
        }

        [Fact]
        public async Task WhenBatchIngestionFails_DelaysAndRetriesWithoutRestartingReceiver()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var receiverCreations = 0;
            var ingestAttempts = 0;
            var client = new ScriptedEventDeadLetterClient(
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
            var eventSubscriptionDeadLetterIngestionBackgroundService = new TestableEventIngestionService(
                new FakeMessageBusClientRegistry(client),
                new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "primary"),
                ingestor,
                new FakeLogger<EventSubscriptionDeadLetterIngestionBackgroundService>())
            {
                TimeProvider = virtualTimeProvider
            };

            await eventSubscriptionDeadLetterIngestionBackgroundService.ExecuteAsync(cts.Token);

            Assert.Equal(1, receiverCreations);
            Assert.Equal(3, ingestAttempts);
            Assert.Equal(TimeSpan.FromSeconds(10), virtualTimeProvider.GetElapsedTime(0));
        }
    }

    private sealed class TestableEventIngestionService(
        IMessageBusClientRegistry clientRegistry,
        EventSubscriptionDeadLetterIngestionSettings settings,
        IDeadLetterBatchIngestor batchIngestor,
        ILogger<EventSubscriptionDeadLetterIngestionBackgroundService> logger)
        : EventSubscriptionDeadLetterIngestionBackgroundService(clientRegistry, settings, batchIngestor, logger)
    {
        public new Task ExecuteAsync(CancellationToken cancellationToken) => base.ExecuteAsync(cancellationToken);
    }

    private sealed class ScriptedEventDeadLetterClient(Func<IDeadLetterReceiver> onCreateReceiver) : IMessageBusClient, IEventCapableMessageBusClient
    {
        public string MessagingSystem => "fake";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotSupportedException();
        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotSupportedException();
        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotSupportedException();
        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IMessageBusSender> CreateEventPublisher(string topicName) => throw new NotSupportedException();
        public Task<IMessageBusProcessor<TEvent>> CreateEventProcessor<TEvent>(string topicName, string subscriptionName, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IMessageBusSender> CreateEventRetrySender(string topicName, string subscriptionName) => throw new NotSupportedException();
        public Task<IDeadLetterReceiver> CreateEventSubscriptionDeadLetterReceiver(string topicName, string subscriptionName) => Task.FromResult(onCreateReceiver());
        public Task<long> GetEventSubscriptionDeadLetterMessageCount(string topicName, string subscriptionName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
