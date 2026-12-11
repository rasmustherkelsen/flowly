using Flowly.Tool.QueueDiscovery;
using Flowly.Tool.Tests.Fakes;

namespace Flowly.Tool.Tests.QueueDiscovery;

public class QueueDiscoveryRunnerTests
{
    public class DiscoverQueues
    {
        [Fact]
        public void WithEventSubmitterOnlySource_DiscoversPublisherOnlyTopicWithoutThrowing()
        {
            var assemblyFile = new FileInfo(typeof(QueueDiscoveryRunnerTests).Assembly.Location);
            var workingDirectory = new DirectoryInfo(Directory.GetCurrentDirectory());
            var sources = new[] { new QueueDiscoverySource(assemblyFile, workingDirectory) };

            var (queues, events, _) = QueueDiscoveryRunner.DiscoverQueues(
                sources,
                typeof(RunnerEventSubmitterConfiguration).FullName,
                workingDirectory);

            Assert.Empty(queues);
            var discoveredEvent = Assert.Single(events);
            Assert.Equal("invoice-issued", discoveredEvent.TopicName);
            Assert.Null(discoveredEvent.SubscriptionName);
        }

        [Fact]
        public void WithDuplicateEventSubmitterSources_DeduplicatesNullSubscriptionEntries()
        {
            var assemblyFile = new FileInfo(typeof(QueueDiscoveryRunnerTests).Assembly.Location);
            var workingDirectory = new DirectoryInfo(Directory.GetCurrentDirectory());
            var sources = new[]
            {
                new QueueDiscoverySource(assemblyFile, workingDirectory),
                new QueueDiscoverySource(assemblyFile, workingDirectory)
            };

            var (_, events, _) = QueueDiscoveryRunner.DiscoverQueues(
                sources,
                typeof(RunnerEventSubmitterConfiguration).FullName,
                workingDirectory);

            var discoveredEvent = Assert.Single(events);
            Assert.Equal("invoice-issued", discoveredEvent.TopicName);
            Assert.Null(discoveredEvent.SubscriptionName);
        }
    }

    [QueueName("invoice-issued")]
    private sealed record InvoiceIssuedEvent;

    private sealed class RunnerEventSubmitterConfiguration : Configuration
    {
        public override void Configure(IFlowlyBuilder builder)
        {
            FakeEventCapableMessageBusClient.RegisterOn(builder);
            builder.AddEventSubmitter<InvoiceIssuedEvent>();
        }
    }
}
