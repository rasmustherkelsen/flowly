using System.Diagnostics;
using Flowly.MessageInfrastructure.Events;
using Flowly.MessageInfrastructure.Events.Telemetry;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Flowly.Tests.MessageInfrastructure.Telemetry;

namespace Flowly.Tests.MessageInfrastructure.Events;

public class EventSubmitterTests
{
    [Collection(TelemetryTestCollection.Name)]
    public class Raise
    {
        [Fact]
        public async Task PublishesEventToTopicNamedInSettings()
        {
            var publisher = new CapturingEventPublisher();
            var client = new FakeEventCapableClient(publisher);
            var registry = new SingleClientRegistry(client, "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("order-1"));

            Assert.Equal("order-placed", client.CreatedPublisherForTopic);
            Assert.Single(publisher.SentMessages);
            Assert.Equal("order-1", ((OrderPlaced)publisher.SentMessages[0].Message).OrderId);
        }

        [Fact]
        public async Task SendsEventWithCustomProperties()
        {
            var publisher = new CapturingEventPublisher();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", new StubPublisherInstrumentation(), SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("x"), customProperties: new Dictionary<string, string> { ["tenant"] = "contoso" });

            Assert.Equal("contoso", publisher.SentMessages[0].Properties.CustomProperties["tenant"]);
        }

        [Fact]
        public async Task WithReservedCustomPropertyKey_ThrowsArgumentExceptionWithoutPublishing()
        {
            var publisher = new CapturingEventPublisher();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", new StubPublisherInstrumentation(), SendStepRunner.None);

            await Assert.ThrowsAsync<ArgumentException>(() => eventSubmitter.Raise(
                new OrderPlaced("x"),
                customProperties: new Dictionary<string, string> { ["flowly-target-subscription"] = "other" }));

            Assert.Empty(publisher.SentMessages);
        }

        [Fact]
        public async Task SentMessageHasGeneratedMessageIdAndEmptyCorrelationId()
        {
            var publisher = new CapturingEventPublisher();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("x"));

            var properties = publisher.SentMessages[0].Properties;
            Assert.True(Guid.TryParse(properties.MessageId, out _));
            Assert.Equal(string.Empty, properties.CorrelationId);
        }

        [Fact]
        public async Task WhenClientIsStreamOnly_ThrowsInvalidOperationExceptionNamingEvents()
        {
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", new FakeStreamOnlyClient(), null);
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", new StubPublisherInstrumentation(), SendStepRunner.None);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => eventSubmitter.Raise(new OrderPlaced("x")));

            Assert.Contains("'primary' does not support events", exception.Message);
        }

        [Fact]
        public async Task WhenClientIsNotEventCapable_ThrowsInvalidOperationException()
        {
            var registry = new SingleClientRegistry(new NonEventCapableClient(), "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => eventSubmitter.Raise(new OrderPlaced("x")));

            Assert.Contains("primary", exception.Message);
            Assert.Contains(nameof(IEventCapableMessageBusClient), exception.Message);
        }

        [Fact]
        public async Task SuccessfulPublish_RecordsRaisedOnInstrumentation()
        {
            var publisher = new CapturingEventPublisher();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Single(instrumentation.Raised);
            Assert.Equal("order-placed", instrumentation.Raised[0].TopicName);
            Assert.Empty(instrumentation.Failed);
        }

        [Fact]
        public async Task WhenPublisherThrows_RecordsFailedAndRethrows()
        {
            var publisher = new ThrowingEventPublisher(new InvalidOperationException("boom"));
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => eventSubmitter.Raise(new OrderPlaced("x")));

            Assert.Equal("boom", exception.Message);
            Assert.Single(instrumentation.Failed);
            Assert.Equal("order-placed", instrumentation.Failed[0]);
            Assert.Empty(instrumentation.Raised);
        }

        [Fact]
        public async Task StartsRaisingActivityWithMessagingSystemAndMessageId()
        {
            var publisher = new CapturingEventPublisher();
            var client = new FakeEventCapableClient(publisher) { MessagingSystem = "fake-bus" };
            var registry = new SingleClientRegistry(client, "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("x"));

            var startedMessageId = publisher.SentMessages[0].Properties.MessageId;
            Assert.Single(instrumentation.Started);
            Assert.Equal("order-placed", instrumentation.Started[0].TopicName);
            Assert.Equal("fake-bus", instrumentation.Started[0].MessagingSystem);
            Assert.Equal(startedMessageId, instrumentation.Started[0].MessageId);
        }

        [Fact]
        public async Task PassesCancellationTokenThroughToPublisher()
        {
            var publisher = new CapturingEventPublisher();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);
            using var cancellationTokenSource = new CancellationTokenSource();

            await eventSubmitter.Raise(new OrderPlaced("x"), cancellationTokenSource.Token);

            Assert.Equal(cancellationTokenSource.Token, publisher.ReceivedTokens.Single());
        }

        [Fact]
        public async Task UsesConfiguredProviderNameToResolveClient()
        {
            var secondaryPublisher = new CapturingEventPublisher();
            var secondaryClient = new FakeEventCapableClient(secondaryPublisher);
            var registry = new TwoClientRegistry(
                "primary",
                new FakeEventCapableClient(new CapturingEventPublisher()),
                "secondary",
                secondaryClient);
            var instrumentation = new StubPublisherInstrumentation();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "secondary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Single(secondaryPublisher.SentMessages);
        }

        [Theory]
        [InlineData(SpanAvailability.Started, "success")]
        [InlineData(SpanAvailability.Started, "failed")]
        [InlineData(SpanAvailability.NoListener, "success")]
        [InlineData(SpanAvailability.NoListener, "failed")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "success")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "failed")]
        public async Task SetsTheOutcomeOnlyOnTheSpanStartedForTheEvent(SpanAvailability spanAvailability, string outcome)
        {
            using var spanScenario = new SpanScenario(spanAvailability);
            using var eventPublisherInstrumentation = new EventPublisherInstrumentation();
            IMessageBusSender publisher = outcome == "failed" ? new ThrowingEventPublisher(new InvalidOperationException("boom")) : new CapturingEventPublisher();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(
                new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary"),
                "order-placed",
                "primary",
                eventPublisherInstrumentation,
                SendStepRunner.None);

            await Record.ExceptionAsync(() => eventSubmitter.Raise(new OrderPlaced("x")));

            spanScenario.AssertOutcome("flowly.event.raise order-placed", outcome);
        }
    }

    public class WhenEventImplementsIOpenTelemetryTagsProvider
    {
        [Fact]
        public async Task SetsTagsOnSpan()
        {
            var publisher = new CapturingEventPublisher();
            var instrumentation = new ActivityReturningStubInstrumentation();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var eventSubmitter = new EventSubmitter<TaggedOrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new TaggedOrderPlaced("order-123"));

            Assert.Equal("order-123", instrumentation.Activity.GetTagItem("order.id"));
        }

        [Fact]
        public async Task WhenEventDoesNotImplementInterface_SetsNoCustomTags()
        {
            var publisher = new CapturingEventPublisher();
            var instrumentation = new ActivityReturningStubInstrumentation();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var eventSubmitter = new EventSubmitter<OrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Null(instrumentation.Activity.GetTagItem("order.id"));
        }

        [Fact]
        public async Task WhenTheTagCodeThrows_PublishesNothingMarksTheSpanFailedRecordsTheFailureAndRethrows()
        {
            var publisher = new CapturingEventPublisher();
            var instrumentation = new ActivityReturningStubInstrumentation();
            var registry = new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary");
            var eventSubmitter = new EventSubmitter<ThrowingTagsOrderPlaced>(registry, "order-placed", "primary", instrumentation, SendStepRunner.None);
            var orderPlaced = new ThrowingTagsOrderPlaced(new InvalidOperationException("boom"));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => eventSubmitter.Raise(orderPlaced));

            Assert.Same(orderPlaced.Exception, exception);
            Assert.Empty(publisher.SentMessages);
            Assert.Equal("failed", instrumentation.Activity.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Error, instrumentation.Activity.Status);
            Assert.Equal(["order-placed"], instrumentation.Failed);
        }
    }

    public class WithSendSteps
    {
        [Fact]
        public async Task StepRunsBeforeAnythingIsPublished()
        {
            var observations = new List<string>();
            var publisher = new CapturingEventPublisher();
            var instrumentation = new StubPublisherInstrumentation();
            var services = new ServiceCollection();
            services.AddSingleton(observations);
            services.AddSingleton<Func<string>>(() => $"published:{publisher.SentMessages.Count},started:{instrumentation.Started.Count}");
            services.AddScoped<ObservingStep>();
            using var serviceProvider = services.BuildServiceProvider();
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, publisher, instrumentation, typeof(ObservingStep));

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Equal(["before:published:0,started:0", "after:published:1,started:1"], observations);
        }

        [Fact]
        public async Task StepThatThrows_PublishesNothingAndRecordsNeitherRaisedNorFailed()
        {
            var publisher = new CapturingEventPublisher();
            var instrumentation = new StubPublisherInstrumentation();
            using var serviceProvider = CreateServiceProvider(typeof(RejectingStep));
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, publisher, instrumentation, typeof(RejectingStep));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => eventSubmitter.Raise(new OrderPlaced("x")));

            Assert.Empty(publisher.SentMessages);
            Assert.Empty(instrumentation.Started);
            Assert.Empty(instrumentation.Raised);
            Assert.Empty(instrumentation.Failed);
        }

        [Fact]
        public async Task StepThatThrows_ExceptionReachesCallerUnchanged()
        {
            using var serviceProvider = CreateServiceProvider(typeof(RejectingStep));
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, new CapturingEventPublisher(), new StubPublisherInstrumentation(), typeof(RejectingStep));

            var exception = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => eventSubmitter.Raise(new OrderPlaced("x")));

            Assert.Equal("rejected", exception.Message);
        }

        [Fact]
        public async Task StepThatSkipsNext_PublishesNothingAndDoesNotThrow()
        {
            var publisher = new CapturingEventPublisher();
            var instrumentation = new StubPublisherInstrumentation();
            using var serviceProvider = CreateServiceProvider(typeof(SkippingStep));
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, publisher, instrumentation, typeof(SkippingStep));

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Empty(publisher.SentMessages);
            Assert.Empty(instrumentation.Raised);
            Assert.Empty(instrumentation.Failed);
        }

        [Fact]
        public async Task StepPassingThrough_PublishesEventAndRecordsRaised()
        {
            var publisher = new CapturingEventPublisher();
            var instrumentation = new StubPublisherInstrumentation();
            using var serviceProvider = CreateServiceProvider(typeof(PassThroughStep));
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, publisher, instrumentation, typeof(PassThroughStep));
            var @event = new OrderPlaced("x");

            await eventSubmitter.Raise(@event);

            Assert.Same(@event, publisher.SentMessages.Single().Message);
            Assert.Single(instrumentation.Raised);
        }

        [Fact]
        public async Task StepForOtherEventType_IsNotRun()
        {
            var publisher = new CapturingEventPublisher();
            using var serviceProvider = CreateServiceProvider(typeof(OrderCancelledOnlyStep));
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, publisher, new StubPublisherInstrumentation(), typeof(OrderCancelledOnlyStep));

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Single(publisher.SentMessages);
        }

        [Fact]
        public async Task StepForRaisedEventType_ReceivesEventAndCancellationToken()
        {
            var contexts = new List<SendStepContext<OrderPlaced>>();
            var services = new ServiceCollection();
            services.AddSingleton(contexts);
            services.AddScoped<ContextCapturingStep>();
            using var serviceProvider = services.BuildServiceProvider();
            var eventSubmitter = CreateEventSubmitter<OrderPlaced>(serviceProvider, new CapturingEventPublisher(), new StubPublisherInstrumentation(), typeof(ContextCapturingStep));
            var @event = new OrderPlaced("x");
            using var cancellationTokenSource = new CancellationTokenSource();

            await eventSubmitter.Raise(@event, cancellationTokenSource.Token);

            var sendStepContext = Assert.Single(contexts);
            Assert.Same(@event, sendStepContext.Message);
            Assert.Equal(cancellationTokenSource.Token, sendStepContext.CancellationToken);
        }

        [Fact]
        public async Task WithoutRegisteredSteps_CreatesNoScope()
        {
            var publisher = new CapturingEventPublisher();
            var eventSubmitter = new EventSubmitter<OrderPlaced>(
                new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary"),
                "order-placed",
                "primary",
                new StubPublisherInstrumentation(),
                new SendStepRunner([], new ThrowingServiceScopeFactory()));

            await eventSubmitter.Raise(new OrderPlaced("x"));

            Assert.Single(publisher.SentMessages);
        }

        private static ServiceProvider CreateServiceProvider(params Type[] stepTypes)
        {
            var services = new ServiceCollection();

            foreach (var stepType in stepTypes)
            {
                services.AddScoped(stepType);
            }

            return services.BuildServiceProvider();
        }

        private static EventSubmitter<TEvent> CreateEventSubmitter<TEvent>(
            IServiceProvider serviceProvider,
            CapturingEventPublisher publisher,
            StubPublisherInstrumentation instrumentation,
            params Type[] stepTypes)
            => new(
                new SingleClientRegistry(new FakeEventCapableClient(publisher), "primary"),
                "order-placed",
                "primary",
                instrumentation,
                new SendStepRunner(
                    stepTypes.Select(stepType => new SendStepRegistration(stepType, SendStepRegistration.ResolveFilterType(stepType))),
                    serviceProvider.GetRequiredService<IServiceScopeFactory>()));
    }

    private record OrderPlaced(string OrderId);

    private record OrderCancelled(string OrderId);

    private sealed class ThrowingServiceScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("no scope expected");
    }

    private sealed class ObservingStep(List<string> observations, Func<string> probe) : SendStep
    {
        public override async Task Handle(SendStepContext<object> context, SendStepDelegate next)
        {
            observations.Add($"before:{probe()}");
            await next();
            observations.Add($"after:{probe()}");
        }
    }

    private sealed class RejectingStep : SendStep
    {
        public override Task Handle(SendStepContext<object> context, SendStepDelegate next)
            => throw new UnauthorizedAccessException("rejected");
    }

    private sealed class SkippingStep : SendStep
    {
        public override Task Handle(SendStepContext<object> context, SendStepDelegate next) => Task.CompletedTask;
    }

    private sealed class PassThroughStep : SendStep;

    private sealed class OrderCancelledOnlyStep : SendStep<OrderCancelled>
    {
        public override Task Handle(SendStepContext<OrderCancelled> context, SendStepDelegate next)
            => throw new UnauthorizedAccessException("must not run");
    }

    private sealed class ContextCapturingStep(List<SendStepContext<OrderPlaced>> contexts) : SendStep<OrderPlaced>
    {
        public override Task Handle(SendStepContext<OrderPlaced> context, SendStepDelegate next)
        {
            contexts.Add(context);

            return next();
        }
    }

    private record TaggedOrderPlaced(string OrderId) : IOpenTelemetryTagsProvider
    {
        public IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags() =>
            [new("order.id", OrderId)];
    }

    private record ThrowingTagsOrderPlaced(Exception Exception) : IOpenTelemetryTagsProvider
    {
        public IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags() => throw Exception;
    }

    private class SingleClientRegistry(IMessageBusClient client, string primaryProviderName) : IMessageBusClientRegistry
    {
        public string PrimaryProviderName { get; } = primaryProviderName;

        public IMessageBusClient GetClient(string providerName)
        {
            return client;
        }

        public bool IsRegistered(string providerName)
        {
            return true;
        }

        public IReadOnlyList<RegisteredTransport> GetAll()
        {
            return [new RegisteredTransport(PrimaryProviderName, true, null)];
        }

        public void Register(string providerName, IMessageBusClient messageBusClient, bool? createTopologyOverride)
        {
        }
    }

    private class TwoClientRegistry(
        string primaryName,
        IMessageBusClient primaryClient,
        string secondaryName,
        IMessageBusClient secondaryClient) : IMessageBusClientRegistry
    {
        public string PrimaryProviderName => primaryName;

        public IMessageBusClient GetClient(string providerName)
        {
            return providerName == primaryName ? primaryClient : secondaryClient;
        }

        public bool IsRegistered(string providerName)
        {
            return providerName == primaryName || providerName == secondaryName;
        }

        public IReadOnlyList<RegisteredTransport> GetAll()
        {
            return
            [
                new RegisteredTransport(primaryName, true, null),
                new RegisteredTransport(secondaryName, false, null)
            ];
        }

        public void Register(string providerName, IMessageBusClient messageBusClient, bool? createTopologyOverride)
        {
        }
    }

    private class FakeEventCapableClient(IMessageBusSender publisher) : IMessageBusClient, IEventCapableMessageBusClient
    {
        public string? CreatedPublisherForTopic { get; private set; }

        public Task<IMessageBusSender> CreateEventPublisher(string topicName)
        {
            CreatedPublisherForTopic = topicName;
            return Task.FromResult(publisher);
        }

        public Task<IMessageBusProcessor<TEvent>> CreateEventProcessor<TEvent>(string topicName, string subscriptionName, MessageBusProcessorOptions options)
        {
            throw new NotSupportedException();
        }

        public Task<IMessageBusSender> CreateEventRetrySender(string topicName, string subscriptionName)
        {
            throw new NotSupportedException();
        }

        public Task<IDeadLetterReceiver> CreateEventSubscriptionDeadLetterReceiver(string topicName, string subscriptionName)
        {
            throw new NotSupportedException();
        }

        public Task<long> GetEventSubscriptionDeadLetterMessageCount(string topicName, string subscriptionName, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public string MessagingSystem { get; set; } = "fake";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName)
        {
            throw new NotSupportedException();
        }

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options)
        {
            throw new NotSupportedException();
        }

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options)
        {
            throw new NotSupportedException();
        }

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName)
        {
            throw new NotSupportedException();
        }

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName)
        {
            throw new NotSupportedException();
        }

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private class NonEventCapableClient : IMessageBusClient
    {
        public string MessagingSystem => "fake";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName)
        {
            throw new NotSupportedException();
        }

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options)
        {
            throw new NotSupportedException();
        }

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options)
        {
            throw new NotSupportedException();
        }

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName)
        {
            throw new NotSupportedException();
        }

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName)
        {
            throw new NotSupportedException();
        }

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private class CapturingEventPublisher : IMessageBusSender
    {
        public List<(object Message, MessageProperties Properties)> SentMessages { get; } = [];
        public List<CancellationToken> ReceivedTokens { get; } = [];

        public Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            SentMessages.Add((message!, messageProperties));
            ReceivedTokens.Add(cancellationToken);
            return Task.CompletedTask;
        }

        public Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private class ThrowingEventPublisher(Exception exception) : IMessageBusSender
    {
        public Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            return Task.FromException(exception);
        }

        public Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private class ActivityReturningStubInstrumentation : IEventPublisherInstrumentation
    {
        public Activity Activity { get; } = new Activity("flowly.event.raise test").Start();
        public List<string> Failed { get; } = [];

        public bool IsEnabled => true;

        public Activity? StartRaising(string topicName, string messagingSystem, string messageId) => Activity;

        public void RecordRaised(string topicName, double durationMs) { }

        public void RecordFailed(string topicName) => Failed.Add(topicName);
    }

    private class StubPublisherInstrumentation : IEventPublisherInstrumentation
    {
        public List<(string TopicName, string MessagingSystem, string MessageId)> Started { get; } = [];
        public List<(string TopicName, double DurationMs)> Raised { get; } = [];
        public List<string> Failed { get; } = [];

        public bool IsEnabled => true;

        public Activity? StartRaising(string topicName, string messagingSystem, string messageId)
        {
            Started.Add((topicName, messagingSystem, messageId));
            return null;
        }

        public void RecordRaised(string topicName, double durationMs)
        {
            Raised.Add((topicName, durationMs));
        }

        public void RecordFailed(string topicName)
        {
            Failed.Add(topicName);
        }
    }
}