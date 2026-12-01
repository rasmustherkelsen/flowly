namespace Flowly.AzureEventHubs.Tests.Fakes;

internal sealed class FakeEventHubsProcessorFactory : IEventHubsProcessorFactory
{
    private readonly Lock _gate = new();
    private readonly List<FakeEventHubsProcessor> _created = [];

    public IReadOnlyList<FakeEventHubsProcessor> Created
    {
        get
        {
            lock (_gate)
            {
                return [.. _created];
            }
        }
    }

    public FakeEventHubsProcessor Processor => Assert.Single(Created);

    public Exception? StartFailure { get; set; }

    public IEventHubsProcessor Create(string eventHubName, string consumerGroup, IEventHubsPartitionCallbacks callbacks)
    {
        var processor = new FakeEventHubsProcessor(eventHubName, consumerGroup, callbacks) { StartFailure = StartFailure };

        lock (_gate)
        {
            _created.Add(processor);
        }

        return processor;
    }
}
