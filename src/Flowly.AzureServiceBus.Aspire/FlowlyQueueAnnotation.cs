using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;

namespace Flowly.AzureServiceBus.Aspire;

internal sealed class FlowlyQueueAnnotation : IResourceAnnotation
{
    private readonly List<IResourceBuilder<AzureServiceBusQueueResource>> _queues = [];
    private readonly Dictionary<string, IResourceBuilder<AzureServiceBusTopicResource>> _topics = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _topicsWithExplicitTimeToLive = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IResourceBuilder<AzureServiceBusSubscriptionResource>> _subscriptions = [];

    public void Add(IResourceBuilder<AzureServiceBusQueueResource> queue) => _queues.Add(queue);

    public bool ContainsQueue(string queueName)
        => _queues.Any(queue => string.Equals(queue.Resource.QueueName, queueName, StringComparison.OrdinalIgnoreCase));

    public bool TryGetTopic(string topicName, out IResourceBuilder<AzureServiceBusTopicResource> topicBuilder)
        => _topics.TryGetValue(topicName, out topicBuilder!);

    public void AddTopic(string topicName, IResourceBuilder<AzureServiceBusTopicResource> topicBuilder, bool hasExplicitTimeToLive)
    {
        _topics[topicName] = topicBuilder;

        if (hasExplicitTimeToLive)
            _topicsWithExplicitTimeToLive.Add(topicName);
    }

    public bool TryMarkTopicTimeToLiveExplicit(string topicName)
        => _topicsWithExplicitTimeToLive.Add(topicName);

    public bool ContainsSubscription(string topicName, string subscriptionName)
        => _subscriptions.Any(subscription => IsSubscription(subscription.Resource, topicName, subscriptionName));

    public void AddSubscription(IResourceBuilder<AzureServiceBusSubscriptionResource> subscription) => _subscriptions.Add(subscription);

    public void CapTimeToLive(TimeSpan maxTimeToLive)
    {
        foreach (var queue in _queues)
        {
            if (queue.Resource.DefaultMessageTimeToLive > maxTimeToLive)
                queue.Resource.DefaultMessageTimeToLive = maxTimeToLive;
        }

        foreach (var topic in _topics.Values)
        {
            if (topic.Resource.DefaultMessageTimeToLive > maxTimeToLive)
                topic.Resource.DefaultMessageTimeToLive = maxTimeToLive;
        }

        foreach (var subscription in _subscriptions)
        {
            if (subscription.Resource.DefaultMessageTimeToLive > maxTimeToLive)
                subscription.Resource.DefaultMessageTimeToLive = maxTimeToLive;
        }
    }

    private static bool IsSubscription(AzureServiceBusSubscriptionResource subscription, string topicName, string subscriptionName)
        => string.Equals(subscription.Parent.TopicName, topicName, StringComparison.OrdinalIgnoreCase)
           && string.Equals(subscription.SubscriptionName, subscriptionName, StringComparison.OrdinalIgnoreCase);
}
