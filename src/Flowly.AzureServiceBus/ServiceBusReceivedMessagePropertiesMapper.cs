using System.Buffers.Binary;
using System.Text;
using Azure.Messaging.ServiceBus;
using Flowly.Transport;

namespace Flowly.AzureServiceBus;

internal static class ServiceBusReceivedMessagePropertiesMapper
{
    public static MessageProperties Map(ServiceBusReceivedMessage message) => new(
        message.MessageId ?? string.Empty,
        message.CorrelationId ?? string.Empty,
        SessionId: message.SessionId,
        RetryCount: GetRetryCount(message.ApplicationProperties),
        Traceparent: GetStringProperty(message.ApplicationProperties, "traceparent"),
        Tracestate: GetStringProperty(message.ApplicationProperties, "tracestate"),
        ReplyTo: string.IsNullOrEmpty(message.ReplyTo) ? null : message.ReplyTo,
        DeliveryCount: message.DeliveryCount)
    {
        CustomProperties = CustomMessageProperties.Read(message.ApplicationProperties!),
        StartBefore = GetStartBefore(message.ApplicationProperties),
        SubmittedBy = GetStringProperty(message.ApplicationProperties, FlowlyMessageProperties.SubmittedBy),
        Redelivered = message.DeliveryCount > 1
    };

    private static int GetRetryCount(IReadOnlyDictionary<string, object> applicationProperties)
    {
        if (!applicationProperties.TryGetValue(FlowlyMessageProperties.RetryCount, out var value)) return 0;

        return value switch
        {
            int i => i,
            long l => (int)l,
            byte[] { Length: 4 } b => BinaryPrimitives.ReadInt32LittleEndian(b),
            _ => 0
        };
    }

    private static DateTimeOffset? GetStartBefore(IReadOnlyDictionary<string, object> applicationProperties)
    {
        if (!applicationProperties.TryGetValue(FlowlyMessageProperties.StartBefore, out var value)) return null;

        return value switch
        {
            long l => DateTimeOffset.FromUnixTimeMilliseconds(l),
            int i => DateTimeOffset.FromUnixTimeMilliseconds(i),
            byte[] b when long.TryParse(Encoding.UTF8.GetString(b), out var parsed) => DateTimeOffset.FromUnixTimeMilliseconds(parsed),
            string s when long.TryParse(s, out var parsed) => DateTimeOffset.FromUnixTimeMilliseconds(parsed),
            _ => null
        };
    }

    private static string? GetStringProperty(IReadOnlyDictionary<string, object> applicationProperties, string key)
        => applicationProperties.TryGetValue(key, out var value) ? value as string : null;
}
