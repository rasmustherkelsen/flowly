using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Tests.Services;

public class DeadLetterIngestionHealthCheckerTests
{
    public class CheckAll
    {
        [Fact]
        public async Task WithNoDeadLetterMessages_DoesNotLogWarning()
        {
            var client = new FakeMessageBusClient { DeadLetterMessageCountToReturn = 0 };
            var (checker, logger) = BuildChecker(client, [new DeadLetterIngestionSettings("orders", "azure-service-bus")], []);

            await checker.CheckAll(CancellationToken.None);

            Assert.DoesNotContain(logger.Messages, m => m.Level == LogLevel.Warning);
        }

        [Fact]
        public async Task WithMessagesPendingAndNoPriorIngestion_LogsWarning()
        {
            var client = new FakeMessageBusClient { DeadLetterMessageCountToReturn = 3 };
            var repository = new FakeDeadLetterRepository { LastIngestionTimeToReturn = null };
            var (checker, logger) = BuildChecker(client, [new DeadLetterIngestionSettings("orders", "azure-service-bus")], [], repository);

            await checker.CheckAll(CancellationToken.None);

            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("orders"));
        }

        [Fact]
        public async Task WithMessagesPendingAndRecentIngestion_DoesNotLogWarning()
        {
            var client = new FakeMessageBusClient { DeadLetterMessageCountToReturn = 3 };
            var repository = new FakeDeadLetterRepository { LastIngestionTimeToReturn = DateTimeOffset.UtcNow };
            var (checker, logger) = BuildChecker(
                client,
                [new DeadLetterIngestionSettings("orders", "azure-service-bus")],
                [],
                repository,
                healthSettings: new DeadLetterIngestionHealthSettings(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5)));

            await checker.CheckAll(CancellationToken.None);

            Assert.DoesNotContain(logger.Messages, m => m.Level == LogLevel.Warning);
        }

        [Fact]
        public async Task WithMessagesPendingAndStaleIngestion_LogsWarning()
        {
            var client = new FakeMessageBusClient { DeadLetterMessageCountToReturn = 3 };
            var repository = new FakeDeadLetterRepository { LastIngestionTimeToReturn = DateTimeOffset.UtcNow.AddHours(-1) };
            var (checker, logger) = BuildChecker(
                client,
                [new DeadLetterIngestionSettings("orders", "azure-service-bus")],
                [],
                repository,
                healthSettings: new DeadLetterIngestionHealthSettings(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5)));

            await checker.CheckAll(CancellationToken.None);

            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("orders"));
        }

        [Fact]
        public async Task WithEventSubscriptionAndMessagesPendingAndNoPriorIngestion_LogsWarningWithDisplayName()
        {
            var client = new FakeMessageBusClient { EventSubscriptionDeadLetterMessageCountToReturn = 2 };
            var repository = new FakeDeadLetterRepository { LastIngestionTimeForSubscriptionToReturn = null };
            var (checker, logger) = BuildChecker(
                client,
                [],
                [new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "azure-service-bus")],
                repository);

            await checker.CheckAll(CancellationToken.None);

            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("order-placed/notification-handler"));
        }

        [Fact]
        public async Task WithEventSubscriptionOnNonEventCapableClient_DoesNotThrowOrLog()
        {
            var client = new NonEventCapableFakeMessageBusClient();
            var (checker, logger) = BuildChecker(
                client,
                [],
                [new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "azure-service-bus")]);

            await checker.CheckAll(CancellationToken.None);

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task WithNoSettings_DoesNothing()
        {
            var (checker, logger) = BuildChecker(new FakeMessageBusClient(), [], []);

            await checker.CheckAll(CancellationToken.None);

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task WhenFirstQueueFails_StillChecksRemainingQueuesAndEventSubscriptions()
        {
            var client = new ScriptedHealthMessageBusClient
            {
                OnGetQueueCount = queueName => queueName == "orders" ? throw new InvalidOperationException("broker error") : 2,
                OnGetEventSubscriptionCount = (_, _) => 4
            };
            var repository = new FakeDeadLetterRepository
            {
                LastIngestionTimeToReturn = null,
                LastIngestionTimeForSubscriptionToReturn = null
            };
            var (checker, logger) = BuildChecker(
                client,
                [new DeadLetterIngestionSettings("orders", "azure-service-bus"), new DeadLetterIngestionSettings("invoices", "azure-service-bus")],
                [new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "azure-service-bus")],
                repository);

            await checker.CheckAll(CancellationToken.None);

            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Error && m.Exception is InvalidOperationException && m.Message.Contains("orders"));
            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("invoices"));
            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("order-placed/notification-handler"));
        }

        [Fact]
        public async Task WhenFirstEventSubscriptionFails_StillChecksRemainingEventSubscriptions()
        {
            var client = new ScriptedHealthMessageBusClient
            {
                OnGetEventSubscriptionCount = (topicName, _) => topicName == "order-placed" ? throw new InvalidOperationException("broker error") : 3
            };
            var repository = new FakeDeadLetterRepository { LastIngestionTimeForSubscriptionToReturn = null };
            var (checker, logger) = BuildChecker(
                client,
                [],
                [
                    new EventSubscriptionDeadLetterIngestionSettings("order-placed", "notification-handler", "azure-service-bus"),
                    new EventSubscriptionDeadLetterIngestionSettings("invoice-paid", "billing-handler", "azure-service-bus")
                ],
                repository);

            await checker.CheckAll(CancellationToken.None);

            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Error && m.Exception is InvalidOperationException && m.Message.Contains("order-placed/notification-handler"));
            Assert.Contains(logger.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("invoice-paid/billing-handler"));
        }

        [Fact]
        public async Task DuringALongOutage_LogsOneExceptionPerFailingSourceSparseRemindersAndRecovery()
        {
            var virtualTimeProvider = new VirtualTimeProvider();
            var failing = true;
            var client = new ScriptedHealthMessageBusClient
            {
                OnGetQueueCount = _ => failing ? throw new InvalidOperationException("broker error") : 0
            };
            var (checker, logger) = BuildChecker(
                client,
                [new DeadLetterIngestionSettings("orders", "azure-service-bus")],
                [],
                timeProvider: virtualTimeProvider);

            await checker.CheckAll(CancellationToken.None);
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
            await checker.CheckAll(CancellationToken.None);
            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval);
            await checker.CheckAll(CancellationToken.None);

            failing = false;
            await checker.CheckAll(CancellationToken.None);

            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Information], logger.Messages.Select(m => m.Level));
            Assert.Single(logger.Messages, m => m.Exception is InvalidOperationException);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailingQueue_StopsWithoutCheckingRemainingQueuesOrLogging()
        {
            using var cts = new CancellationTokenSource();
            var checkedQueues = new List<string>();
            var client = new ScriptedHealthMessageBusClient
            {
                OnGetQueueCount = queueName =>
                {
                    checkedQueues.Add(queueName);
                    cts.Cancel();
                    throw new InvalidOperationException("broker error");
                }
            };
            var (checker, logger) = BuildChecker(
                client,
                [new DeadLetterIngestionSettings("orders", "azure-service-bus"), new DeadLetterIngestionSettings("invoices", "azure-service-bus")],
                []);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checker.CheckAll(cts.Token));

            Assert.Equal(["orders"], checkedQueues);
            Assert.Empty(logger.Messages);
        }
    }

    private static (DeadLetterIngestionHealthChecker Checker, FakeLogger<DeadLetterIngestionHealthChecker> Logger) BuildChecker(
        IMessageBusClient client,
        IEnumerable<DeadLetterIngestionSettings> queueSettings,
        IEnumerable<EventSubscriptionDeadLetterIngestionSettings> eventSubscriptionSettings,
        FakeDeadLetterRepository? repository = null,
        DeadLetterIngestionHealthSettings? healthSettings = null,
        TimeProvider? timeProvider = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDeadLetterRepository>(repository ?? new FakeDeadLetterRepository());
        var scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var logger = new FakeLogger<DeadLetterIngestionHealthChecker>();

        var checker = new DeadLetterIngestionHealthChecker(
            new FakeMessageBusClientRegistry(client),
            queueSettings,
            eventSubscriptionSettings,
            healthSettings ?? new DeadLetterIngestionHealthSettings(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5)),
            scopeFactory,
            logger)
        {
            TimeProvider = timeProvider ?? TimeProvider.System
        };

        return (checker, logger);
    }

    private sealed class ScriptedHealthMessageBusClient : IMessageBusClient, IEventCapableMessageBusClient
    {
        public Func<string, long>? OnGetQueueCount { get; set; }

        public Func<string, string, long>? OnGetEventSubscriptionCount { get; set; }

        public string MessagingSystem => "fake";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();
        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();
        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();
        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotImplementedException();
        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();
        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => Task.FromResult(OnGetQueueCount?.Invoke(queueName) ?? 0);
        public Task<IMessageBusSender> CreateEventPublisher(string topicName) => throw new NotImplementedException();
        public Task<IMessageBusProcessor<TEvent>> CreateEventProcessor<TEvent>(string topicName, string subscriptionName, MessageBusProcessorOptions options) => throw new NotImplementedException();
        public Task<IMessageBusSender> CreateEventRetrySender(string topicName, string subscriptionName) => throw new NotImplementedException();
        public Task<IDeadLetterReceiver> CreateEventSubscriptionDeadLetterReceiver(string topicName, string subscriptionName) => throw new NotImplementedException();
        public Task<long> GetEventSubscriptionDeadLetterMessageCount(string topicName, string subscriptionName, CancellationToken cancellationToken = default)
            => Task.FromResult(OnGetEventSubscriptionCount?.Invoke(topicName, subscriptionName) ?? 0);
    }

    private sealed class NonEventCapableFakeMessageBusClient : IMessageBusClient
    {
        public string MessagingSystem => "fake-non-event";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();
        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();
        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();
        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotImplementedException();
        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();
        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
