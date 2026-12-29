using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Flowly.Transport;

namespace Flowly.AzureServiceBus;

internal class MessageBusSender(ServiceBusSender serviceBusSender, long? maxMessageSizeBytes, IReadOnlyDictionary<string, object>? extraApplicationProperties = null) : IMessageBusSender, IAsyncDisposable
{
    public async Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        ValidateMessageSize(body.Length);
        await CommonSend(new ServiceBusMessage(body), messageProperties, cancellationToken, sizeAlreadyValidated: true);
    }

    public async Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default)
    {
        await CommonSend(new ServiceBusMessage(), messageProperties, cancellationToken);
    }

    public async Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default)
    {
        ValidateMessageSize(Encoding.UTF8.GetByteCount(rawBody));

        var message = new ServiceBusMessage(BinaryData.FromString(rawBody))
        {
            MessageId = Guid.NewGuid().ToString()
        };

        foreach (var (key, value) in applicationProperties)
        {
            if (!DeadLetterReceivedMessage.IsBrokerDeadLetterProperty(key))
            {
                message.ApplicationProperties[key] = value;
            }
        }

        if (Activity.Current?.Id is { } traceparent)
        {
            message.ApplicationProperties["traceparent"] = traceparent;

            if (Activity.Current.TraceStateString is { Length: > 0 } tracestate)
                message.ApplicationProperties["tracestate"] = tracestate;
            else
                message.ApplicationProperties.Remove("tracestate");
        }

        if (extraApplicationProperties is not null)
        {
            foreach (var (key, value) in extraApplicationProperties)
            {
                message.ApplicationProperties[key] = value;
            }
        }

        await serviceBusSender.SendMessageAsync(message, cancellationToken);
    }

    private async Task CommonSend(ServiceBusMessage serviceBusMessage, MessageProperties messageProperties, CancellationToken cancellationToken, bool sizeAlreadyValidated = false)
    {
        foreach (var (key, value) in messageProperties.CustomProperties)
        {
            serviceBusMessage.ApplicationProperties[key] = value;
        }

        if (!string.IsNullOrEmpty(messageProperties.MessageId))
            serviceBusMessage.MessageId = messageProperties.MessageId;

        if (!string.IsNullOrEmpty(messageProperties.CorrelationId))
            serviceBusMessage.CorrelationId = messageProperties.CorrelationId;

        if (!string.IsNullOrEmpty(messageProperties.ReplyTo))
            serviceBusMessage.ReplyTo = messageProperties.ReplyTo;

        if (!string.IsNullOrEmpty(messageProperties.SessionId))
            serviceBusMessage.SessionId = messageProperties.SessionId;

        if (messageProperties.RetryCount > 0)
            serviceBusMessage.ApplicationProperties[FlowlyMessageProperties.RetryCount] = messageProperties.RetryCount;

        if (messageProperties.StartBefore is { } startBefore)
            serviceBusMessage.ApplicationProperties[FlowlyMessageProperties.StartBefore] = startBefore.ToUnixTimeMilliseconds();

        if (messageProperties.SubmittedBy is { } submittedBy)
            serviceBusMessage.ApplicationProperties[FlowlyMessageProperties.SubmittedBy] = submittedBy;

        if (!string.IsNullOrEmpty(messageProperties.RequeuedDeadLetterId))
            serviceBusMessage.ApplicationProperties[FlowlyMessageProperties.RequeuedDeadLetterId] = messageProperties.RequeuedDeadLetterId;

        if (messageProperties.ScheduledEnqueueTime.HasValue)
            serviceBusMessage.ScheduledEnqueueTime = messageProperties.ScheduledEnqueueTime.Value;

        if (Activity.Current?.Id is { } traceparent)
            serviceBusMessage.ApplicationProperties["traceparent"] = traceparent;

        if (Activity.Current?.TraceStateString is { Length: > 0 } tracestate)
            serviceBusMessage.ApplicationProperties["tracestate"] = tracestate;

        if (extraApplicationProperties is not null)
            foreach (var (key, value) in extraApplicationProperties)
                serviceBusMessage.ApplicationProperties[key] = value;

        if (!sizeAlreadyValidated)
            ValidateMessageSize(serviceBusMessage.Body?.ToMemory().Length ?? 0);

        await serviceBusSender.SendMessageAsync(serviceBusMessage, cancellationToken);
    }

    private void ValidateMessageSize(long bodySize)
    {
        if (maxMessageSizeBytes.HasValue && bodySize > maxMessageSizeBytes.Value)
            throw new MessageTooLargeException(serviceBusSender.EntityPath, bodySize, maxMessageSizeBytes.Value);
    }

    public async ValueTask DisposeAsync()
    {
        await serviceBusSender.DisposeAsync();
    }
}