using Flowly.Transport;

namespace Flowly.InMemory.Tests;

public class InMemoryTopologyCreatorTests
{
    public class CreateTopology
    {
        [Fact]
        public async Task CompletesWithoutError()
        {
            var broker = new InMemoryBroker(new InMemoryOptions());
            var topologyCreator = new InMemoryTopologyCreator(broker);

            await topologyCreator.CreateTopology([], CancellationToken.None);
        }
    }

    public class CreateEventTopology
    {
        [Fact]
        public async Task WithSubscriptionDescription_PreCreatesSubscriptionChannelOnBroker()
        {
            var broker = new InMemoryBroker(new InMemoryOptions());
            var topologyCreator = new InMemoryTopologyCreator(broker);
            IEventDescription[] eventDescriptions = [new FakeEventSubscriptionDescription("order-placed", "billing-handler")];

            await topologyCreator.CreateEventTopology(eventDescriptions, CancellationToken.None);

            var channels = broker.GetTopicSubscriptionChannels("order-placed", null);
            Assert.Single(channels);
            Assert.Same(broker.GetEventSubscriptionChannel("order-placed", "billing-handler"), channels[0]);
        }

        [Fact]
        public async Task WithTopicOnlyDescription_DoesNotCreateSubscriptionChannel()
        {
            var broker = new InMemoryBroker(new InMemoryOptions());
            var topologyCreator = new InMemoryTopologyCreator(broker);
            IEventDescription[] eventDescriptions = [new FakeEventDescription("order-placed")];

            await topologyCreator.CreateEventTopology(eventDescriptions, CancellationToken.None);

            Assert.Empty(broker.GetTopicSubscriptionChannels("order-placed", null));
        }

        [Fact]
        public async Task WithMultipleSubscriptionsOnSameTopic_PreCreatesAllSubscriptionChannels()
        {
            var broker = new InMemoryBroker(new InMemoryOptions());
            var topologyCreator = new InMemoryTopologyCreator(broker);
            IEventDescription[] eventDescriptions =
            [
                new FakeEventSubscriptionDescription("order-placed", "billing-handler"),
                new FakeEventSubscriptionDescription("order-placed", "shipping-handler")
            ];

            await topologyCreator.CreateEventTopology(eventDescriptions, CancellationToken.None);

            var channels = broker.GetTopicSubscriptionChannels("order-placed", null);
            Assert.Equal(2, channels.Count);
        }
    }

    private sealed class FakeEventDescription(string topicName) : IEventDescription
    {
        public string TopicName => topicName;
        public TimeSpan? DefaultMessageTimeToLive => null;
        public bool? DeadLetterOnMessageExpiration => null;
    }

    private sealed class FakeEventSubscriptionDescription(string topicName, string subscriptionName) : IEventSubscriptionDescription
    {
        public string TopicName => topicName;
        public string SubscriptionName => subscriptionName;
        public TimeSpan? DefaultMessageTimeToLive => null;
        public bool? DeadLetterOnMessageExpiration => null;
    }
}
