using Azure.Messaging.ServiceBus;
using Flowly.Transport;

namespace Flowly.AzureServiceBus;

internal class DeadLetterReceivedMessage(ServiceBusReceivedMessage message) : IDeadLetterMessage
{
    internal ServiceBusReceivedMessage ServiceBusReceivedMessage { get; } = message;
    public string MessageId { get; } = string.IsNullOrWhiteSpace(message.MessageId)
        ? Guid.NewGuid().ToString()
        : message.MessageId;

    public string RawBody => ServiceBusReceivedMessage.Body.ToString();

    public IReadOnlyDictionary<string, object> ApplicationProperties { get; } = FilterApplicationProperties(message.ApplicationProperties);

    public string? DeadLetterReason { get; } = message.DeadLetterReason;

    public string? DeadLetterErrorDescription { get; } = message.DeadLetterErrorDescription;

    public DateTimeOffset EnqueuedTime { get; } = message.EnqueuedTime;

    internal static bool IsBrokerDeadLetterProperty(string key)
        => string.Equals(key, "DeadLetterReason", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "DeadLetterErrorDescription", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, object> FilterApplicationProperties(IReadOnlyDictionary<string, object> applicationProperties)
    {
        var filtered = new Dictionary<string, object>(applicationProperties.Count);

        foreach (var (key, value) in applicationProperties)
        {
            if (!IsBrokerDeadLetterProperty(key))
            {
                filtered[key] = value;
            }
        }

        return filtered;
    }
}