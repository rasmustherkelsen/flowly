using Flowly.DeadLetters.DatabaseModel;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Telemetry;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.InMemory;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Flowly.DeadLetters.Tests;

public class DeadLetterRequeueResolutionEndToEndTests
{
    public class QueueDeadLetterResolution
    {
        [Fact]
        public async Task WhenRequeuedMessageSucceeds_RemovesRecordAndEmitsRequeueSucceededEvent()
        {
            var dbName = $"dl-e2e-success-{Guid.NewGuid():N}";
            var connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            var handlerGate = new FlakyHandlerGate { ShouldFail = true };
            var events = new SignallingDeadLetterEvents();

            using var host = BuildHost(connectionString, handlerGate, events);
            await host.StartAsync();

            try
            {
                await using (var sendScope = host.Services.CreateAsyncScope())
                {
                    var sender = sendScope.ServiceProvider.GetRequiredService<IMessageSender>();
                    await sender.Send(new FlakyOrderMessage("order-1"));
                }

                await handlerGate.WaitForAttempt(1);
                await IngestQueueDeadLetters(host.Services, "flaky-order");

                var deadLetterId = await GetSinglePendingDeadLetterId(host.Services);

                handlerGate.ShouldFail = false;

                await using (var requeueScope = host.Services.CreateAsyncScope())
                {
                    var deadLetterService = requeueScope.ServiceProvider.GetRequiredService<IDeadLetterService>();
                    await deadLetterService.Requeue(deadLetterId, "ops@example.com");
                }

                var resolved = await events.WaitForRequeueSucceeded();

                Assert.Equal(deadLetterId, resolved.MessageId);
                Assert.Equal("flaky-order", resolved.QueueName);
                Assert.Equal("ops@example.com", resolved.RequeuedBy);

                await using var checkScope = host.Services.CreateAsyncScope();
                var remaining = await checkScope.ServiceProvider.GetRequiredService<IDeadLetterService>().GetDeadLetters();
                Assert.Empty(remaining);
            }
            finally
            {
                await host.StopAsync();
            }
        }

        [Fact]
        public async Task WhenRequeuedMessageDeadLettersAgain_ReplacesSupersededRequeuedRecordWithNewPendingRecord()
        {
            var dbName = $"dl-e2e-fail-again-{Guid.NewGuid():N}";
            var connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            var handlerGate = new FlakyHandlerGate { ShouldFail = true };
            var events = new SignallingDeadLetterEvents();

            using var host = BuildHost(connectionString, handlerGate, events);
            await host.StartAsync();

            try
            {
                await using (var sendScope = host.Services.CreateAsyncScope())
                {
                    var sender = sendScope.ServiceProvider.GetRequiredService<IMessageSender>();
                    await sender.Send(new FlakyOrderMessage("order-2"));
                }

                await handlerGate.WaitForAttempt(1);
                await IngestQueueDeadLetters(host.Services, "flaky-order");
                var originalId = await GetSinglePendingDeadLetterId(host.Services);

                await using (var requeueScope = host.Services.CreateAsyncScope())
                {
                    var deadLetterService = requeueScope.ServiceProvider.GetRequiredService<IDeadLetterService>();
                    await deadLetterService.Requeue(originalId, "ops@example.com");
                }

                await handlerGate.WaitForAttempt(2);
                await IngestQueueDeadLetters(host.Services, "flaky-order");

                await using var checkScope = host.Services.CreateAsyncScope();
                var all = await checkScope.ServiceProvider.GetRequiredService<IDeadLetterService>().GetDeadLetters();
                var single = Assert.Single(all);
                Assert.NotEqual(originalId, single.MessageId);
                Assert.Equal(DeadLetterStatus.Pending, single.Status);
            }
            finally
            {
                await host.StopAsync();
            }
        }
    }

    public class EventDeadLetterResolution
    {
        [Fact]
        public async Task WhenRequeuedEventSucceeds_RemovesRecordAndEmitsRequeueSucceededEvent()
        {
            var dbName = $"dl-e2e-event-{Guid.NewGuid():N}";
            var connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            var handlerGate = new FlakyHandlerGate { ShouldFail = true };
            var events = new SignallingDeadLetterEvents();

            using var host = BuildEventHost(connectionString, handlerGate, events);
            await host.StartAsync();

            try
            {
                await using (var sendScope = host.Services.CreateAsyncScope())
                {
                    var eventSender = sendScope.ServiceProvider.GetRequiredService<IEventSender>();
                    await eventSender.RaiseEvent(new FlakyOrderEvent("event-1"));
                }

                var resolver = host.Services.GetRequiredService<ITopologyNameResolver>();
                var topicName = resolver.ResolveEventName<FlakyOrderEvent>();
                var subscriptionName = resolver.ResolveSubscriptionName<FlakyOrderEventHandler>();

                await handlerGate.WaitForAttempt(1);
                await IngestEventDeadLetters(host.Services, topicName, subscriptionName);

                var deadLetterId = await GetSinglePendingDeadLetterId(host.Services);

                handlerGate.ShouldFail = false;

                await using (var requeueScope = host.Services.CreateAsyncScope())
                {
                    var deadLetterService = requeueScope.ServiceProvider.GetRequiredService<IDeadLetterService>();
                    await deadLetterService.Requeue(deadLetterId, "ops@example.com");
                }

                var resolved = await events.WaitForRequeueSucceeded();

                Assert.Equal(deadLetterId, resolved.MessageId);
                Assert.Equal(topicName, resolved.QueueName);
                Assert.Equal(subscriptionName, resolved.SubscriptionName);
                Assert.Equal("ops@example.com", resolved.RequeuedBy);

                await using var checkScope = host.Services.CreateAsyncScope();
                var remaining = await checkScope.ServiceProvider.GetRequiredService<IDeadLetterService>().GetDeadLetters();
                Assert.Empty(remaining);
            }
            finally
            {
                await host.StopAsync();
            }
        }
    }

    private static IHost BuildHost(string connectionString, FlakyHandlerGate handlerGate, SignallingDeadLetterEvents events)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(handlerGate);
        builder.Services.AddSingleton<IDeadLetterEvents>(events);
        builder.AddFlowly(flowly =>
        {
            flowly
                .UseInMemory()
                .AddSQLiteDeadLetterTracking(connectionString, enableMigrations: true)
                .AddMessageSubmitter<FlakyOrderMessage>()
                .AddMessageHandler<FlakyOrderMessage, FlakyOrderMessageHandler>();
        });

        return builder.Build();
    }

    private static IHost BuildEventHost(string connectionString, FlakyHandlerGate handlerGate, SignallingDeadLetterEvents events)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(handlerGate);
        builder.Services.AddSingleton<IDeadLetterEvents>(events);
        builder.AddFlowly(flowly =>
        {
            flowly
                .UseInMemory()
                .AddSQLiteDeadLetterTracking(connectionString, enableMigrations: true)
                .AddEventSubmitter<FlakyOrderEvent>()
                .AddEventHandler<FlakyOrderEvent, FlakyOrderEventHandler>();
        });

        return builder.Build();
    }

    private static async Task IngestQueueDeadLetters(IServiceProvider services, string queueName)
    {
        var registry = services.GetRequiredService<IMessageBusClientRegistry>();
        var providerName = registry.PrimaryProviderName;
        var client = registry.GetClient(providerName);
        var ingestor = services.GetRequiredService<IDeadLetterBatchIngestor>();
        await using var receiver = await client.CreateDeadLetterReceiver(queueName);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var batch = await receiver.ReceiveMessages(1, TimeSpan.FromMilliseconds(200), timeout.Token);
            if (batch.Count > 0)
            {
                await ingestor.IngestForQueue(receiver, batch, providerName, queueName, timeout.Token);
                return;
            }
        }
    }

    private static async Task IngestEventDeadLetters(IServiceProvider services, string topicName, string subscriptionName)
    {
        var registry = services.GetRequiredService<IMessageBusClientRegistry>();
        var providerName = registry.PrimaryProviderName;
        var client = registry.GetClient<Flowly.Transport.IEventCapableMessageBusClient>(providerName);
        var ingestor = services.GetRequiredService<IDeadLetterBatchIngestor>();
        await using var receiver = await client.CreateEventSubscriptionDeadLetterReceiver(topicName, subscriptionName);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var batch = await receiver.ReceiveMessages(1, TimeSpan.FromMilliseconds(200), timeout.Token);
            if (batch.Count > 0)
            {
                await ingestor.IngestForEventSubscription(receiver, batch, providerName, topicName, subscriptionName, $"{topicName}/{subscriptionName}", timeout.Token);
                return;
            }
        }
    }

    private static async Task<string> GetSinglePendingDeadLetterId(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var deadLetters = await scope.ServiceProvider.GetRequiredService<IDeadLetterService>().GetDeadLetters();
        var deadLetter = Assert.Single(deadLetters);
        Assert.Equal(DeadLetterStatus.Pending, deadLetter.Status);
        return deadLetter.MessageId;
    }

    private record FlakyOrderMessage(string OrderId);

    private record FlakyOrderEvent(string OrderId);

    private sealed class FlakyHandlerGate
    {
        private int _attempts;
        private readonly object _lock = new();
        private readonly Dictionary<int, TaskCompletionSource> _waiters = new();

        public bool ShouldFail { get; set; }

        public void RecordAttempt()
        {
            lock (_lock)
            {
                _attempts++;
                foreach (var (target, tcs) in _waiters)
                {
                    if (_attempts >= target)
                    {
                        tcs.TrySetResult();
                    }
                }
            }
        }

        public async Task WaitForAttempt(int attempt)
        {
            Task task;
            lock (_lock)
            {
                if (_attempts >= attempt)
                    return;

                if (!_waiters.TryGetValue(attempt, out var tcs))
                {
                    tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters[attempt] = tcs;
                }

                task = tcs.Task;
            }

            await task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class FlakyOrderMessageHandler(FlakyHandlerGate gate) : MessageHandler<FlakyOrderMessage>
    {
        public override Task Handle(IMessageContext<FlakyOrderMessage> messageContext)
        {
            var shouldFail = gate.ShouldFail;
            gate.RecordAttempt();

            if (shouldFail)
                throw new InvalidOperationException("Simulated failure");

            return Task.CompletedTask;
        }
    }

    private sealed class FlakyOrderEventHandler(FlakyHandlerGate gate) : EventHandlerBase<FlakyOrderEvent>
    {
        public override Task Handle(IEventContext<FlakyOrderEvent> eventContext, CancellationToken cancellationToken)
        {
            var shouldFail = gate.ShouldFail;
            gate.RecordAttempt();

            if (shouldFail)
                throw new InvalidOperationException("Simulated event failure");

            return Task.CompletedTask;
        }
    }

    private sealed class SignallingDeadLetterEvents : IDeadLetterEvents
    {
        private readonly TaskCompletionSource<ResolvedEvent> _requeueSucceeded = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void DeadLetterRecorded(string messageId, string providerName, string queueName, string? subscriptionName) { }

        public void DeadLetterRequeueSucceeded(string messageId, string? providerName, string queueName, string? subscriptionName, string? requeuedBy)
            => _requeueSucceeded.TrySetResult(new ResolvedEvent(messageId, providerName, queueName, subscriptionName, requeuedBy));

        public Task<ResolvedEvent> WaitForRequeueSucceeded()
            => _requeueSucceeded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        internal sealed record ResolvedEvent(string MessageId, string? ProviderName, string QueueName, string? SubscriptionName, string? RequeuedBy);
    }
}
