using Flowly.Tool.QueueDiscovery;
using Flowly.Tool.Tests.Fakes;

namespace Flowly.Tool.Tests.QueueDiscovery;

public class FlowlyQueueDiscoveryTests
{
    public class DiscoverQueues
    {
        [Fact]
        public void WithEventSubmitterOnlyConfiguration_DiscoversEventWithNullSubscriptionName()
        {
            var flowlyQueueDiscovery = new FlowlyQueueDiscovery();

            var result = flowlyQueueDiscovery.DiscoverQueues(
                typeof(FlowlyQueueDiscoveryTests).Assembly.Location,
                typeof(EventSubmitterOnlyConfiguration).FullName,
                Directory.GetCurrentDirectory());

            var discoveredEvent = Assert.Single(result.EventDefinitions);
            Assert.Equal("order-placed", discoveredEvent.TopicName);
            Assert.Null(discoveredEvent.SubscriptionName);
        }

        [Fact]
        public void WithEventSubmitterAndEventHandlerConfiguration_DiscoversBothEntriesOrderedSafely()
        {
            var flowlyQueueDiscovery = new FlowlyQueueDiscovery();

            var result = flowlyQueueDiscovery.DiscoverQueues(
                typeof(FlowlyQueueDiscoveryTests).Assembly.Location,
                typeof(EventSubmitterAndSubscriberConfiguration).FullName,
                Directory.GetCurrentDirectory());

            Assert.Equal(2, result.EventDefinitions.Count);
            Assert.Equal("order-placed", result.EventDefinitions[0].TopicName);
            Assert.Null(result.EventDefinitions[0].SubscriptionName);
            Assert.Equal("order-placed", result.EventDefinitions[1].TopicName);
            Assert.Equal("notify-order-placed-event-handler", result.EventDefinitions[1].SubscriptionName);
        }
    }

    [QueueName("order-placed")]
    private sealed record OrderPlacedEvent;

    private sealed class NotifyOrderPlacedEventHandler : EventHandlerBase<OrderPlacedEvent>
    {
        public override Task Handle(IEventContext<OrderPlacedEvent> eventContext, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class EventSubmitterOnlyConfiguration : Configuration
    {
        public override void Configure(IFlowlyBuilder builder)
        {
            FakeEventCapableMessageBusClient.RegisterOn(builder);
            builder.AddEventSubmitter<OrderPlacedEvent>();
        }
    }

    private sealed class EventSubmitterAndSubscriberConfiguration : Configuration
    {
        public override void Configure(IFlowlyBuilder builder)
        {
            FakeEventCapableMessageBusClient.RegisterOn(builder);
            builder.AddEventHandler<OrderPlacedEvent, NotifyOrderPlacedEventHandler>();
            builder.AddEventSubmitter<OrderPlacedEvent>();
        }
    }
}
