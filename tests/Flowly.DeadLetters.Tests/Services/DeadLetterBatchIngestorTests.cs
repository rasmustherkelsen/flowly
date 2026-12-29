using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flowly.DeadLetters.Tests.Services;

public class DeadLetterBatchIngestorTests
{
    public class IngestForQueue
    {
        [Fact]
        public async Task OnSuccess_CompletesEachMessage()
        {
            var repository = new FakeDeadLetterRepository();
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" }, new() { MessageId = "msg-2" } };

            await ingestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None);

            Assert.Equal(2, receiver.CompletedMessages.Count);
            Assert.Empty(receiver.AbandonedMessages);
        }

        [Fact]
        public async Task OnSuccess_SavesBatchToRepositoryUnderTheQueueName()
        {
            var repository = new FakeDeadLetterRepository();
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" } };

            await ingestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None);

            Assert.Equal("orders", repository.SavedQueueName);
            Assert.Single(repository.SavedMessages);
        }

        [Fact]
        public async Task WhenRepositoryThrows_AbandonsEachMessage()
        {
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" }, new() { MessageId = "msg-2" } };

            await ingestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None);

            Assert.Equal(2, receiver.AbandonedMessages.Count);
            Assert.Empty(receiver.CompletedMessages);
        }

        [Fact]
        public async Task WhenRepositoryThrows_DoesNotThrow()
        {
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);

            await ingestor.IngestForQueue(receiver, [new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders", CancellationToken.None);
        }

        [Fact]
        public async Task WhenCompleteMessageThrowsPartway_DoesNotAbandonAlreadyCompletedMessages()
        {
            var repository = new FakeDeadLetterRepository();
            var receiver = new FakeDeadLetterReceiver { MessageIdToThrowOnComplete = "msg-2" };
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" }, new() { MessageId = "msg-2" }, new() { MessageId = "msg-3" } };

            var succeeded = await ingestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None);

            Assert.False(succeeded);
            Assert.Equal(["msg-1"], receiver.CompletedMessages.Select(m => m.MessageId));
            Assert.Equal(["msg-2", "msg-3"], receiver.AbandonedMessages.Select(m => m.MessageId));
        }

        [Fact]
        public async Task DuringALongPersistenceOutage_LogsOneExceptionSparseRemindersAndRecovery()
        {
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var fakeLogger = new FakeLogger<DeadLetterBatchIngestor>();
            var virtualTimeProvider = new VirtualTimeProvider();
            var deadLetterBatchIngestor = BuildIngestor(repository, fakeLogger, virtualTimeProvider);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" } };

            Assert.False(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
            Assert.False(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));
            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval);
            Assert.False(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));

            repository.ThrowOnSaveBatch = false;
            Assert.True(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));

            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Information, LogLevel.Information], fakeLogger.Messages.Select(m => m.Level));
            Assert.Single(fakeLogger.Messages, m => m.Exception is InvalidOperationException);
            Assert.Contains("works again", fakeLogger.Messages[2].Message);
        }

        [Fact]
        public async Task DuringALongCompletionOutage_LogsOneExceptionSparseRemindersAndRecovery()
        {
            var repository = new FakeDeadLetterRepository();
            var receiver = new FakeDeadLetterReceiver { MessageIdToThrowOnComplete = "msg-1" };
            var fakeLogger = new FakeLogger<DeadLetterBatchIngestor>();
            var virtualTimeProvider = new VirtualTimeProvider();
            var deadLetterBatchIngestor = BuildIngestor(repository, fakeLogger, virtualTimeProvider);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" } };

            Assert.False(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
            Assert.False(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));
            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval);
            Assert.False(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));

            receiver.MessageIdToThrowOnComplete = null;
            Assert.True(await deadLetterBatchIngestor.IngestForQueue(receiver, messages, "primary", "orders", CancellationToken.None));

            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Information, LogLevel.Information], fakeLogger.Messages.Select(m => m.Level));
            Assert.Single(fakeLogger.Messages, m => m.Exception is InvalidOperationException);
            Assert.Contains("works again", fakeLogger.Messages[2].Message);
        }

        [Fact]
        public async Task WhenCancelledDuringSave_ThrowsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var fakeLogger = new FakeLogger<DeadLetterBatchIngestor>();
            var deadLetterBatchIngestor = BuildIngestor(repository, fakeLogger);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                deadLetterBatchIngestor.IngestForQueue(receiver, [new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders", cts.Token));

            Assert.Empty(fakeLogger.Messages);
        }
    }

    public class IngestForEventSubscription
    {
        [Fact]
        public async Task OnSuccess_CompletesEachMessage()
        {
            var repository = new FakeDeadLetterRepository();
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" }, new() { MessageId = "msg-2" } };

            await ingestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None);

            Assert.Equal(2, receiver.CompletedMessages.Count);
            Assert.Empty(receiver.AbandonedMessages);
        }

        [Fact]
        public async Task OnSuccess_SavesBatchToRepositoryUnderTopicAndSubscriptionName()
        {
            var repository = new FakeDeadLetterRepository();
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" } };

            await ingestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None);

            Assert.Equal("primary", repository.SavedProviderName);
            Assert.Equal("order-placed", repository.SavedQueueName);
            Assert.Equal("notification-handler", repository.SavedSubscriptionName);
            Assert.Single(repository.SavedMessages);
        }

        [Fact]
        public async Task WhenRepositoryThrows_AbandonsEachMessage()
        {
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" }, new() { MessageId = "msg-2" } };

            await ingestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None);

            Assert.Equal(2, receiver.AbandonedMessages.Count);
            Assert.Empty(receiver.CompletedMessages);
        }

        [Fact]
        public async Task WhenRepositoryThrows_DoesNotThrow()
        {
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var ingestor = BuildIngestor(repository);

            var succeeded = await ingestor.IngestForEventSubscription(receiver, [new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None);

            Assert.False(succeeded);
        }

        [Fact]
        public async Task DuringALongPersistenceOutage_LogsOneExceptionSparseRemindersAndRecovery()
        {
            var repository = new FakeDeadLetterRepository { ThrowOnSaveBatch = true };
            var receiver = new FakeDeadLetterReceiver();
            var fakeLogger = new FakeLogger<DeadLetterBatchIngestor>();
            var virtualTimeProvider = new VirtualTimeProvider();
            var deadLetterBatchIngestor = BuildIngestor(repository, fakeLogger, virtualTimeProvider);
            var messages = new FakeDeadLetterMessage[] { new() { MessageId = "msg-1" } };

            Assert.False(await deadLetterBatchIngestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None));
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
            Assert.False(await deadLetterBatchIngestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None));
            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval);
            Assert.False(await deadLetterBatchIngestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None));

            repository.ThrowOnSaveBatch = false;
            Assert.True(await deadLetterBatchIngestor.IngestForEventSubscription(receiver, messages, "primary", "order-placed", "notification-handler", "order-placed/notification-handler", CancellationToken.None));

            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Information, LogLevel.Information], fakeLogger.Messages.Select(m => m.Level));
            Assert.Single(fakeLogger.Messages, m => m.Exception is InvalidOperationException);
        }
    }

    private static DeadLetterBatchIngestor BuildIngestor(
        FakeDeadLetterRepository repository,
        ILogger<DeadLetterBatchIngestor>? logger = null,
        TimeProvider? timeProvider = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDeadLetterRepository>(repository);
        var scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        return new DeadLetterBatchIngestor(scopeFactory, logger ?? NullLogger<DeadLetterBatchIngestor>.Instance)
        {
            TimeProvider = timeProvider ?? TimeProvider.System
        };
    }
}
