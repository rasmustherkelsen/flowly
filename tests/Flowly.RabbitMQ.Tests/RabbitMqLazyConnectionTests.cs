using RabbitMQ.Client;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqLazyConnectionTests
{
    public class CreateTopologyRecoveryFilter
    {
        [Fact]
        public void ForAConsumerOfAQueueTheCallerSaysIsNotRecovered_ExcludesIt()
        {
            var topologyRecoveryFilter = RabbitMqLazyConnection.CreateTopologyRecoveryFilter(queueName => queueName == "events-stream");

            Assert.False(topologyRecoveryFilter.ConsumerFilter(new FakeRecordedConsumer("events-stream")));
        }

        [Fact]
        public void ForAConsumerOfAnyOtherQueue_IncludesIt()
        {
            var topologyRecoveryFilter = RabbitMqLazyConnection.CreateTopologyRecoveryFilter(queueName => queueName == "events-stream");

            Assert.True(topologyRecoveryFilter.ConsumerFilter(new FakeRecordedConsumer("orders")));
        }
    }

    public class DisposeAsync
    {
        [Fact]
        public async Task WhenNeverConnected_DoesNotThrow()
        {
            var rabbitMqLazyConnection = new RabbitMqLazyConnection("amqp://guest:guest@localhost:5672/", "test-connection");

            await rabbitMqLazyConnection.DisposeAsync();
        }
    }

    private sealed class FakeRecordedConsumer(string queue) : IRecordedConsumer
    {
        public string Queue { get; } = queue;

        public IDictionary<string, object?>? Arguments => null;

        public bool AutoAck => false;

        public string ConsumerTag => "tag";

        public bool Exclusive => false;
    }
}
