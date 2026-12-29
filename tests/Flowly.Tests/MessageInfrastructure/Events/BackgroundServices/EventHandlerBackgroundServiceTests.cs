using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.DeadLetters;
using Flowly.MessageInfrastructure.Events;
using Flowly.MessageInfrastructure.Events.BackgroundServices;
using Flowly.MessageInfrastructure.Events.Telemetry;
using Flowly.MessageInfrastructure.HandlerSteps;
using Flowly.Tests.MessageInfrastructure.BackgroundServices;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using Flowly.Tests.Fakes;
using Flowly.Tests.MessageInfrastructure.Telemetry;
using Flowly.MessageInfrastructure.Telemetry;

namespace Flowly.Tests.MessageInfrastructure.Events.BackgroundServices;

public class EventHandlerBackgroundServiceTests
{
    private static (EventHandlerBackgroundService<TestEvent, RecordingEventHandler> backgroundService,
        FakeEventCapableMessageBusClient client,
        RecordingEventHandler handler)
        Build(int maxRetries = 0, int retryDelaySeconds = 0, FlowlyOptions? flowlyOptions = null, IEventHandlerInstrumentation? instrumentation = null, IRequeuedDeadLetterNotifier? requeuedDeadLetterNotifier = null, string providerName = "azure-service-bus")
    {
        var handler = new RecordingEventHandler();
        var client = new FakeEventCapableMessageBusClient();
        var registry = new FakeMessageBusClientRegistry(client);
        var settings = new EventHandlerSettings<TestEvent, RecordingEventHandler>(
            TopicName: "order-placed",
            SubscriptionName: "audit",
            ProviderName: providerName,
            HandlerName: "RecordingEventHandler",
            MaxConcurrentCalls: 1,
            MaxRetries: maxRetries,
            RetryDelaySeconds: retryDelaySeconds);

        var scopeFactory = new FakeServiceScopeFactory<RecordingEventHandler>(handler);
        var backgroundService = new EventHandlerBackgroundService<TestEvent, RecordingEventHandler>(
            registry,
            scopeFactory,
            settings,
            NullLogger<EventHandlerBackgroundService<TestEvent, RecordingEventHandler>>.Instance,
            instrumentation ?? new NullEventHandlerInstrumentation(),
            HandlerStepRunner.None,
            new NonRetryableExceptionClassifier(flowlyOptions ?? new FlowlyOptions()),
            requeuedDeadLetterNotifier);

        return (backgroundService, client, handler);
    }

    private static (EventHandlerBackgroundService<TestEvent, StepAwareEventHandler> backgroundService,
        FakeEventCapableMessageBusClient client)
        BuildWithSteps(List<string> log, Type[] stepTypes, int maxRetries = 0)
    {
        var services = new ServiceCollection();
        services.AddSingleton(log);
        services.AddScoped<ScopedState>();
        services.AddScoped<StepAwareEventHandler>();

        foreach (var stepType in stepTypes)
        {
            services.AddScoped(stepType);
        }

        var serviceProvider = services.BuildServiceProvider();
        var handlerStepRunner = new HandlerStepRunner(stepTypes.Select(stepType => new HandlerStepRegistration(stepType, HandlerStepRegistration.ResolveFilterType(stepType))));
        var client = new FakeEventCapableMessageBusClient();
        var settings = new EventHandlerSettings<TestEvent, StepAwareEventHandler>(
            TopicName: "order-placed",
            SubscriptionName: "audit",
            ProviderName: "azure-service-bus",
            HandlerName: "StepAwareEventHandler",
            MaxConcurrentCalls: 1,
            MaxRetries: maxRetries,
            RetryDelaySeconds: 0);
        var backgroundService = new EventHandlerBackgroundService<TestEvent, StepAwareEventHandler>(
            new FakeMessageBusClientRegistry(client),
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            settings,
            NullLogger<EventHandlerBackgroundService<TestEvent, StepAwareEventHandler>>.Instance,
            new NullEventHandlerInstrumentation(),
            handlerStepRunner,
            new NonRetryableExceptionClassifier(new FlowlyOptions()));

        return (backgroundService, client);
    }

    private static async Task<FakeEventBusProcessor<TestEvent>> StartProcessing(
        EventHandlerBackgroundService<TestEvent, StepAwareEventHandler> backgroundService,
        FakeEventCapableMessageBusClient client)
    {
        await backgroundService.StartAsync(CancellationToken.None);
        var processor = await client.ProcessorCreated;
        await processor.Started;
        return processor;
    }

    public class Execute
    {
        [Fact]
        public async Task CreatesEventProcessorWithTopicAndSubscriptionFromSettings()
        {
            var (backgroundService, client, _) = Build();

            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal("order-placed", processor.TopicName);
            Assert.Equal("audit", processor.SubscriptionName);
        }

        [Fact]
        public async Task CreatesEventProcessorWithPeekLockMode()
        {
            var (backgroundService, client, _) = Build();

            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(MessageBusReceiveMode.PeekLock, processor.Options.ReceiveMode);
        }

        [Fact]
        public async Task StartsProcessingMessages()
        {
            var (backgroundService, client, _) = Build();

            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(processor.StartProcessingWasCalled);
        }

        [Fact]
        public async Task WithNonEventCapableClient_ExecuteTaskFaultsWithInvalidOperationException()
        {
            var notEventCapableClient = new NonEventCapableClient();
            var registry = new FakeMessageBusClientRegistry(notEventCapableClient);
            var settings = new EventHandlerSettings<TestEvent, RecordingEventHandler>(
                "order-placed", "audit", "azure-service-bus", "RecordingEventHandler");
            var scopeFactory = new FakeServiceScopeFactory<RecordingEventHandler>(new RecordingEventHandler());
            var backgroundService = new EventHandlerBackgroundService<TestEvent, RecordingEventHandler>(
                registry,
                scopeFactory,
                settings,
                NullLogger<EventHandlerBackgroundService<TestEvent, RecordingEventHandler>>.Instance,
                new NullEventHandlerInstrumentation(),
                HandlerStepRunner.None,
                new NonRetryableExceptionClassifier(new FlowlyOptions()));

            await backgroundService.StartAsync(CancellationToken.None);

            await Assert.ThrowsAsync<InvalidOperationException>(() => backgroundService.ExecuteTask!);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class OnProcessMessage
    {
        [Fact]
        public async Task InvokesHandlerWithEventContextContainingBody()
        {
            var (backgroundService, client, handler) = Build();
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var @event = new TestEvent("order-1");
            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(@event));

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.NotNull(handler.ReceivedContext);
            Assert.Equal(@event, handler.ReceivedContext!.Event);
        }

        [Fact]
        public async Task PassesMessageIdAndCorrelationIdToContext()
        {
            var (backgroundService, client, handler) = Build();
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var properties = new MessageProperties("msg-1", "corr-1");
            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e"), properties));

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal("msg-1", handler.ReceivedContext!.MessageId);
            Assert.Equal("corr-1", handler.ReceivedContext.CorrelationId);
        }

        [Fact]
        public async Task OnSuccessfulHandling_CompletesMessage()
        {
            var (backgroundService, client, _) = Build();
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("ok"));
            await processor.FireProcessMessage(receivedMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.Completed);
        }

        [Theory]
        [InlineData(SpanAvailability.Started, "success")]
        [InlineData(SpanAvailability.Started, "failed")]
        [InlineData(SpanAvailability.Started, "retry")]
        [InlineData(SpanAvailability.NoListener, "success")]
        [InlineData(SpanAvailability.NoListener, "failed")]
        [InlineData(SpanAvailability.NoListener, "retry")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "success")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "failed")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "retry")]
        public async Task SetsTheOutcomeOnlyOnTheSpanStartedForTheEvent(SpanAvailability spanAvailability, string outcome)
        {
            using var eventHandlerInstrumentation = new EventHandlerInstrumentation();
            var (backgroundService, client, handler) = Build(maxRetries: outcome == "retry" ? 1 : 0, instrumentation: eventHandlerInstrumentation);
            handler.ThrowOnNext = outcome == "success" ? null : new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            using var spanScenario = new SpanScenario(spanAvailability);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("order-1")));

            spanScenario.AssertOutcome("flowly.event.handle order-placed", outcome);
            await backgroundService.StopAsync(CancellationToken.None);
        }

        [Fact]
        public async Task WhenTheHandlerLeavesItsOwnActivityCurrent_SetsTheOutcomeOnTheFlowlySpan()
        {
            using var userActivity = new Activity("user");
            using var eventHandlerInstrumentation = new EventHandlerInstrumentation();
            var (backgroundService, client, handler) = Build(instrumentation: eventHandlerInstrumentation);
            handler.OnHandle = () => userActivity.Start();
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            using var spanScenario = new SpanScenario(SpanAvailability.Started);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("order-1")));

            SpanScenario.AssertUntouched(userActivity);
            spanScenario.AssertOutcome("flowly.event.handle order-placed", "success");
            await backgroundService.StopAsync(CancellationToken.None);
        }

        [Fact]
        public async Task WhenTheTagCodeThrows_MarksTheEventSpanFailedAndRethrowsWithoutRunningTheHandler()
        {
            using var eventHandlerInstrumentation = new EventHandlerInstrumentation();
            var (backgroundService, client, handler) = Build(instrumentation: eventHandlerInstrumentation);
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            using var spanScenario = new SpanScenario(SpanAvailability.Started);
            var tagsException = new InvalidOperationException("boom");
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("order-1", tagsException));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => processor.FireProcessMessage(receivedMessage));

            Assert.Same(tagsException, exception);
            Assert.Null(handler.ReceivedContext);
            Assert.False(receivedMessage.Completed);
            Assert.False(receivedMessage.DeadLettered);
            spanScenario.AssertOutcome("flowly.event.handle order-placed", "failed");
            await backgroundService.StopAsync(CancellationToken.None);
        }

        [Theory]
        [InlineData(SpanAvailability.Started)]
        [InlineData(SpanAvailability.NoListener)]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan)]
        public async Task WhenTheRetryRepublishFails_SetsFailedOnlyOnTheSpanStartedForTheEventAndRethrows(SpanAvailability spanAvailability)
        {
            using var eventHandlerInstrumentation = new EventHandlerInstrumentation();
            var (backgroundService, client, handler) = Build(maxRetries: 1, instrumentation: eventHandlerInstrumentation);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            var republishFailure = new TimeoutException("broker down");
            client.FailureToThrowOnCreateEventRetrySender = republishFailure;
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            using var spanScenario = new SpanScenario(spanAvailability);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("order-1"));

            var exception = await Assert.ThrowsAsync<TimeoutException>(() => processor.FireProcessMessage(receivedMessage));

            Assert.Same(republishFailure, exception);
            Assert.False(receivedMessage.Completed);
            spanScenario.AssertOutcome("flowly.event.handle order-placed", "failed");
            await backgroundService.StopAsync(CancellationToken.None);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class OnProcessMessageWithCorruptBody
    {
        [Fact]
        public async Task DeadLettersMessage()
        {
            var (backgroundService, client, _) = Build();
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var poisonMessage = new ThrowingReceivedMessage<TestEvent>();
            await processor.FireProcessMessage(poisonMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(poisonMessage.DeadLettered);
        }

        [Fact]
        public async Task DoesNotInvokeHandler()
        {
            var (backgroundService, client, handler) = Build();
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            await processor.FireProcessMessage(new ThrowingReceivedMessage<TestEvent>());

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Null(handler.ReceivedContext);
        }

        [Theory]
        [InlineData(SpanAvailability.Started)]
        [InlineData(SpanAvailability.NoListener)]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan)]
        public async Task SetsFailedOnlyOnTheSpanStartedForTheEvent(SpanAvailability spanAvailability)
        {
            using var eventHandlerInstrumentation = new EventHandlerInstrumentation();
            var (backgroundService, client, _) = Build(instrumentation: eventHandlerInstrumentation);
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            using var spanScenario = new SpanScenario(spanAvailability);

            await processor.FireProcessMessage(new ThrowingReceivedMessage<TestEvent>());

            spanScenario.AssertOutcome("flowly.event.handle order-placed", "failed");
            await backgroundService.StopAsync(CancellationToken.None);
        }
    }

    public class OnHandlerThrowsBelowMaxRetries
    {
        [Fact]
        public async Task RepublishesMessageViaRetrySender()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 3);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 0));
            await processor.FireProcessMessage(receivedMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Single(client.RetrySenders);
            Assert.Single(client.RetrySenders[0].SentMessages);
        }

        [Fact]
        public async Task IncrementsRetryCountOnRepublishedMessage()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 3);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 1));
            await processor.FireProcessMessage(receivedMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            var (_, props) = client.RetrySenders[0].SentMessages[0];
            Assert.Equal(2, props.RetryCount);
        }

        [Fact]
        public async Task SetsScheduledEnqueueTimeUsingRetryDelay()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 3, retryDelaySeconds: 30);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var beforeCall = DateTimeOffset.UtcNow;
            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e")));

            await backgroundService.StopAsync(CancellationToken.None);

            var (_, props) = client.RetrySenders[0].SentMessages[0];
            Assert.NotNull(props.ScheduledEnqueueTime);
            Assert.True(props.ScheduledEnqueueTime!.Value >= beforeCall + TimeSpan.FromSeconds(30) - TimeSpan.FromSeconds(1));
        }

        [Fact]
        public async Task CompletesOriginalMessage()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 3);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));
            await processor.FireProcessMessage(receivedMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.Completed);
            Assert.False(receivedMessage.DeadLettered);
        }
    }

    public class OnHandlerThrowsAtMaxRetries
    {
        [Fact]
        public async Task DeadLettersMessage()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 2);
            handler.ThrowOnNext = new InvalidOperationException("final");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 2));
            await processor.FireProcessMessage(receivedMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.DeadLettered);
        }

        [Fact]
        public async Task DeadLetterReasonIsExceptionMessage()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 2);
            handler.ThrowOnNext = new InvalidOperationException("final");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 2));
            await processor.FireProcessMessage(receivedMessage);

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal("final", receivedMessage.DeadLetterReason);
        }

        [Fact]
        public async Task DoesNotRepublishForRetry()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 2);
            handler.ThrowOnNext = new InvalidOperationException("final");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 2)));

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Empty(client.RetrySenders);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class OnHandlerThrowsNonRetryableException
    {
        [Fact]
        public async Task MessageRejectedExceptionWithRetriesLeft_DeadLettersImmediatelyWithReason()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 3);
            handler.ThrowOnNext = new MessageRejectedException("not allowed");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 0));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.DeadLettered);
            Assert.Equal("not allowed", receivedMessage.DeadLetterReason);
        }

        [Fact]
        public async Task MessageRejectedExceptionWithRetriesLeft_DoesNotRepublishForRetry()
        {
            var (backgroundService, client, handler) = Build(maxRetries: 3);
            handler.ThrowOnNext = new MessageRejectedException("not allowed");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e")));
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Empty(client.RetrySenders);
        }

        [Fact]
        public async Task RegisteredNonRetryableException_DeadLettersImmediately()
        {
            var flowlyOptions = new FlowlyOptions();
            flowlyOptions.NonRetryable<UnauthorizedAccessException>();
            var (backgroundService, client, handler) = Build(maxRetries: 3, flowlyOptions: flowlyOptions);
            handler.ThrowOnNext = new UnauthorizedAccessException("forbidden");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.DeadLettered);
            Assert.Equal("forbidden", receivedMessage.DeadLetterReason);
            Assert.Empty(client.RetrySenders);
        }

        [Fact]
        public async Task UnregisteredException_StillRetries()
        {
            var flowlyOptions = new FlowlyOptions();
            flowlyOptions.NonRetryable<UnauthorizedAccessException>();
            var (backgroundService, client, handler) = Build(maxRetries: 3, flowlyOptions: flowlyOptions);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.False(receivedMessage.DeadLettered);
            Assert.Single(Assert.Single(client.RetrySenders).SentMessages);
        }

        [Theory]
        [InlineData(SpanAvailability.Started)]
        [InlineData(SpanAvailability.NoListener)]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan)]
        public async Task SetsFailedOnlyOnTheSpanStartedForTheEvent(SpanAvailability spanAvailability)
        {
            var flowlyOptions = new FlowlyOptions();
            flowlyOptions.NonRetryable<InvalidOperationException>();
            using var eventHandlerInstrumentation = new EventHandlerInstrumentation();
            var (backgroundService, client, handler) = Build(maxRetries: 1, flowlyOptions: flowlyOptions, instrumentation: eventHandlerInstrumentation);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            using var spanScenario = new SpanScenario(spanAvailability);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("order-1")));

            spanScenario.AssertOutcome("flowly.event.handle order-placed", "failed");
            await backgroundService.StopAsync(CancellationToken.None);
        }
    }

    public class OnProcessMessageWithHandlerSteps
    {
        [Fact]
        public async Task RunsStepAroundHandlerAndCompletesMessage()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(LoggingStep)]);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(["step:before", "handler", "step:after"], log);
            Assert.True(receivedMessage.Completed);
        }

        [Fact]
        public async Task StepAndHandlerShareScopedService()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(ScopedStateStep)]);
            var processor = await StartProcessing(backgroundService, client);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e")));
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(["handler:state=from-step"], log);
        }

        [Fact]
        public async Task PassesEventAndMessagePropertiesToStepContext()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(ContextRecordingStep)]);
            var processor = await StartProcessing(backgroundService, client);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e-1"), new MessageProperties("msg-1", "corr-1")));
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(["step:e-1:msg-1:StepAwareEventHandler", "handler"], log);
        }

        [Fact]
        public async Task OnlyRunsStepsWhoseFilterMatchesTheEvent()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(UnrelatedFilterStep), typeof(AuditedEventStep), typeof(EveryMessageStep)]);
            var processor = await StartProcessing(backgroundService, client);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e")));
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(["audited-step", "every-step", "handler"], log);
        }

        [Fact]
        public async Task WithStepNotCallingNext_CompletesEventWithoutInvokingHandler()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(SkippingStep)]);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(["step:skipped"], log);
            Assert.True(receivedMessage.Completed);
        }

        [Fact]
        public async Task WithStepSwallowingHandlerException_CompletesEvent()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(SwallowingStep), typeof(ThrowingHandlerTriggerStep)]);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.Completed);
            Assert.False(receivedMessage.DeadLettered);
        }

        [Fact]
        public async Task WithThrowingStepAndNoRetriesLeft_DeadLettersEvent()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(ThrowingStep)]);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.DeadLettered);
            Assert.Equal("step failed", receivedMessage.DeadLetterReason);
            Assert.Empty(log);
        }

        [Fact]
        public async Task WithThrowingStepAndRetriesLeft_RepublishesEventWithIncrementedRetryCount()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(ThrowingStep)], maxRetries: 2);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 0));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            var (_, props) = Assert.Single(Assert.Single(client.RetrySenders).SentMessages);
            Assert.Equal(1, props.RetryCount);
            Assert.True(receivedMessage.Completed);
            Assert.False(receivedMessage.DeadLettered);
        }

        [Fact]
        public async Task WithThrowingHandlerAndRetriesLeft_RepublishesEventAfterStepsRan()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(LoggingStep), typeof(ThrowingHandlerTriggerStep)], maxRetries: 2);
            var processor = await StartProcessing(backgroundService, client);

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("e")));
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal(["step:before", "handler:throwing"], log);
            Assert.Single(Assert.Single(client.RetrySenders).SentMessages);
        }

        [Fact]
        public async Task WithThrowingHandlerAtMaxRetries_DeadLettersEvent()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(LoggingStep), typeof(ThrowingHandlerTriggerStep)], maxRetries: 2);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 2));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.DeadLettered);
            Assert.Equal("handler failed", receivedMessage.DeadLetterReason);
            Assert.Empty(client.RetrySenders);
        }

        [Fact]
        public async Task WithStepRejectingMessageAndRetriesLeft_DeadLettersEventWithoutRetry()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(RejectingStep)], maxRetries: 2);
            var processor = await StartProcessing(backgroundService, client);
            var receivedMessage = new FakeReceivedMessage<TestEvent>(new TestEvent("e"), new MessageProperties("m", "c", null, RetryCount: 0));

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(receivedMessage.DeadLettered);
            Assert.Equal("step rejected", receivedMessage.DeadLetterReason);
            Assert.Empty(client.RetrySenders);
        }

        [Fact]
        public async Task WithCorruptBody_DeadLettersBeforeAnyStepRuns()
        {
            var log = new List<string>();
            var (backgroundService, client) = BuildWithSteps(log, [typeof(LoggingStep)]);
            var processor = await StartProcessing(backgroundService, client);
            var poisonMessage = new ThrowingReceivedMessage<TestEvent>();

            await processor.FireProcessMessage(poisonMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.True(poisonMessage.DeadLettered);
            Assert.Empty(log);
        }
    }

    public class OnProcessError
    {
        [Fact]
        public async Task DoesNotThrow()
        {
            var (backgroundService, client, _) = Build();

            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            var exception = await Record.ExceptionAsync(() =>
                processor.FireProcessError(new ErrorDetails(new Exception("boom"), "endpoint")));

            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Null(exception);
        }
    }

    private interface IAuditedEvent;

    private interface IUnrelatedEvent;

    private record TestEvent(string Value, Exception? TagsException = null) : IAuditedEvent, IOpenTelemetryTagsProvider
    {
        public IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags() => TagsException is null ? [] : throw TagsException;
    }

    private sealed class ScopedState
    {
        public string? Value { get; set; }
        public bool ThrowInHandler { get; set; }
    }

    private sealed class StepAwareEventHandler(List<string> log, ScopedState scopedState) : EventHandlerBase<TestEvent>
    {
        public override Task Handle(IEventContext<TestEvent> eventContext, CancellationToken cancellationToken)
        {
            if (scopedState.ThrowInHandler)
            {
                log.Add("handler:throwing");
                throw new InvalidOperationException("handler failed");
            }

            log.Add(scopedState.Value is null ? "handler" : $"handler:state={scopedState.Value}");
            return Task.CompletedTask;
        }
    }

    private sealed class LoggingStep(List<string> log) : HandlerStep<TestEvent>
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<TestEvent> context)
        {
            log.Add("step:before");
            return Task.CompletedTask;
        }

        protected override Task OnAfterHandlerExecution(HandlerStepContext<TestEvent> context)
        {
            log.Add("step:after");
            return Task.CompletedTask;
        }
    }

    private sealed class ContextRecordingStep(List<string> log) : HandlerStep<TestEvent>
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<TestEvent> context)
        {
            log.Add($"step:{context.Message.Value}:{context.Properties.MessageId}:{context.HandlerType.Name}");
            return Task.CompletedTask;
        }
    }

    private sealed class ScopedStateStep(ScopedState scopedState) : HandlerStep<TestEvent>
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<TestEvent> context)
        {
            scopedState.Value = "from-step";
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingHandlerTriggerStep(ScopedState scopedState) : HandlerStep<TestEvent>
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<TestEvent> context)
        {
            scopedState.ThrowInHandler = true;
            return Task.CompletedTask;
        }
    }

    private sealed class AuditedEventStep(List<string> log) : HandlerStep<IAuditedEvent>
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<IAuditedEvent> context)
        {
            log.Add("audited-step");
            return Task.CompletedTask;
        }
    }

    private sealed class UnrelatedFilterStep(List<string> log) : HandlerStep<IUnrelatedEvent>
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<IUnrelatedEvent> context)
        {
            log.Add("unrelated-step");
            return Task.CompletedTask;
        }
    }

    private sealed class EveryMessageStep(List<string> log) : HandlerStep
    {
        protected override Task OnBeforeHandlerExecution(HandlerStepContext<object> context)
        {
            log.Add("every-step");
            return Task.CompletedTask;
        }
    }

    private sealed class SkippingStep(List<string> log) : HandlerStep<TestEvent>
    {
        public override Task Handle(HandlerStepContext<TestEvent> context, HandlerStepDelegate next)
        {
            log.Add("step:skipped");
            return Task.CompletedTask;
        }
    }

    private sealed class SwallowingStep : HandlerStep<TestEvent>
    {
        public override async Task Handle(HandlerStepContext<TestEvent> context, HandlerStepDelegate next)
        {
            try
            {
                await next();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private sealed class RejectingStep : HandlerStep<TestEvent>
    {
        public override Task Handle(HandlerStepContext<TestEvent> context, HandlerStepDelegate next)
            => throw new MessageRejectedException("step rejected");
    }

    private sealed class ThrowingStep : HandlerStep<TestEvent>
    {
        public override Task Handle(HandlerStepContext<TestEvent> context, HandlerStepDelegate next)
            => throw new InvalidOperationException("step failed");
    }

    public class RequeuedDeadLetterNotification
    {
        [Fact]
        public async Task WhenEventWithRequeuedDeadLetterIdSucceeds_NotifiesWithProviderAndId()
        {
            var notifier = new RecordingRequeuedDeadLetterNotifier();
            var (backgroundService, client, _) = Build(requeuedDeadLetterNotifier: notifier, providerName: "secondary");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            var receivedMessage = new FakeReceivedMessage<TestEvent>(
                new TestEvent("ok"),
                new MessageProperties("e-new", "c-1") { RequeuedDeadLetterId = "dl-event-1" });

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Equal([("secondary", "dl-event-1")], notifier.Notifications);
        }

        [Fact]
        public async Task WhenEventHasNoRequeuedDeadLetterId_DoesNotNotify()
        {
            var notifier = new RecordingRequeuedDeadLetterNotifier();
            var (backgroundService, client, _) = Build(requeuedDeadLetterNotifier: notifier);
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;

            await processor.FireProcessMessage(new FakeReceivedMessage<TestEvent>(new TestEvent("ok")));
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Empty(notifier.Notifications);
        }

        [Fact]
        public async Task WhenEventFailsAndRetries_DoesNotNotifyAndPreservesRequeuedDeadLetterId()
        {
            var notifier = new RecordingRequeuedDeadLetterNotifier();
            var (backgroundService, client, handler) = Build(maxRetries: 2, requeuedDeadLetterNotifier: notifier);
            handler.ThrowOnNext = new InvalidOperationException("boom");
            await backgroundService.StartAsync(CancellationToken.None);
            var processor = await client.ProcessorCreated;
            await processor.Started;
            var receivedMessage = new FakeReceivedMessage<TestEvent>(
                new TestEvent("retry"),
                new MessageProperties("e-new", "c-1") { RequeuedDeadLetterId = "dl-event-1" });

            await processor.FireProcessMessage(receivedMessage);
            await backgroundService.StopAsync(CancellationToken.None);

            Assert.Empty(notifier.Notifications);
            var retrySender = Assert.Single(client.RetrySenders);
            var retried = Assert.Single(retrySender.SentMessages);
            Assert.Equal("dl-event-1", retried.Properties.RequeuedDeadLetterId);
        }
    }

    private sealed class RecordingRequeuedDeadLetterNotifier : IRequeuedDeadLetterNotifier
    {
        public List<(string ProviderName, string DeadLetterMessageId)> Notifications { get; } = [];

        public Task NotifySucceeded(string providerName, string deadLetterMessageId, CancellationToken cancellationToken = default)
        {
            Notifications.Add((providerName, deadLetterMessageId));
            return Task.CompletedTask;
        }
    }

    private class RecordingEventHandler : EventHandlerBase<TestEvent>
    {
        public IEventContext<TestEvent>? ReceivedContext { get; private set; }
        public Exception? ThrowOnNext { get; set; }
        public Action? OnHandle { get; set; }

        public override Task Handle(IEventContext<TestEvent> eventContext, CancellationToken cancellationToken)
        {
            ReceivedContext = eventContext;
            OnHandle?.Invoke();

            if (ThrowOnNext is { } toThrow)
            {
                ThrowOnNext = null;
                throw toThrow;
            }

            return Task.CompletedTask;
        }
    }

    private class NonEventCapableClient : IMessageBusClient
    {
        public string MessagingSystem => "fake";

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotImplementedException();

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private class FakeEventCapableMessageBusClient : IMessageBusClient, IEventCapableMessageBusClient
    {
        private readonly TaskCompletionSource<FakeEventBusProcessor<TestEvent>> _processorCreated = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<FakeEventBusProcessor<TestEvent>> ProcessorCreated => _processorCreated.Task;

        public string MessagingSystem => "fake";

        public List<RecordingEventBusSender> RetrySenders { get; } = new();

        public Exception? FailureToThrowOnCreateEventRetrySender { get; set; }

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotImplementedException();

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<IMessageBusSender> CreateEventPublisher(string topicName) => throw new NotImplementedException();

        public Task<IMessageBusProcessor<TEvent>> CreateEventProcessor<TEvent>(string topicName, string subscriptionName, MessageBusProcessorOptions options)
        {
            var processor = new FakeEventBusProcessor<TEvent>(topicName, subscriptionName, options);
            _processorCreated.SetResult((FakeEventBusProcessor<TestEvent>)(object)processor);
            return Task.FromResult<IMessageBusProcessor<TEvent>>(processor);
        }

        public Task<IMessageBusSender> CreateEventRetrySender(string topicName, string subscriptionName)
        {
            if (FailureToThrowOnCreateEventRetrySender is not null)
                return Task.FromException<IMessageBusSender>(FailureToThrowOnCreateEventRetrySender);

            var sender = new RecordingEventBusSender(topicName, subscriptionName);
            RetrySenders.Add(sender);
            return Task.FromResult<IMessageBusSender>(sender);
        }

        public Task<IDeadLetterReceiver> CreateEventSubscriptionDeadLetterReceiver(string topicName, string subscriptionName) => throw new NotImplementedException();

        public Task<long> GetEventSubscriptionDeadLetterMessageCount(string topicName, string subscriptionName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private class FakeEventBusProcessor<TMessage>(string topicName, string subscriptionName, MessageBusProcessorOptions options) : IMessageBusProcessor<TMessage>
    {
        private readonly TaskCompletionSource _startedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string TopicName { get; } = topicName;
        public string SubscriptionName { get; } = subscriptionName;
        public MessageBusProcessorOptions Options { get; } = options;
        public bool StartProcessingWasCalled { get; private set; }
        public Task Started => _startedTcs.Task;

        public event Func<IReceivedMessage<TMessage>, CancellationToken, Task>? ProcessMessage;
        public event Func<ErrorDetails, Task>? ProcessError;

        public Task StartProcessingMessages(CancellationToken cancellationToken = default)
        {
            StartProcessingWasCalled = true;
            _startedTcs.SetResult();
            return Task.CompletedTask;
        }

        public Task StopProcessing(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task FireProcessMessage(IReceivedMessage<TMessage> message)
        {
            return ProcessMessage?.Invoke(message, CancellationToken.None) ?? Task.CompletedTask;
        }

        public Task FireProcessError(ErrorDetails error)
        {
            return ProcessError?.Invoke(error) ?? Task.CompletedTask;
        }
    }

    private class RecordingEventBusSender(string topicName, string subscriptionName) : IMessageBusSender
    {
        public string TopicName { get; } = topicName;
        public string SubscriptionName { get; } = subscriptionName;
        public List<(object Body, MessageProperties Properties)> SentMessages { get; } = new();

        public Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            SentMessages.Add((message!, messageProperties));
            return Task.CompletedTask;
        }

        public Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
