using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Flowly.Transport;
using RabbitMQ.Client;

namespace Flowly.RabbitMQ;

internal class RabbitMqEventPublisher(string exchangeName, IChannel channel, long? maxMessageSizeBytes) : IMessageBusSender, IAsyncDisposable
{
    private static readonly IDictionary<string, object?> EmptyHeaders = FrozenDictionary<string, object?>.Empty;

    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        await Publish(body, messageProperties, cancellationToken);
    }

    public async Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default)
    {
        await Publish(ReadOnlyMemory<byte>.Empty, messageProperties, cancellationToken);
    }

    public async Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default)
    {
        ValidateMessageSize(Encoding.UTF8.GetByteCount(rawBody));

        var body = Encoding.UTF8.GetBytes(rawBody);
        var headers = new Dictionary<string, object?>(applicationProperties.Count + 2);

        foreach (var (key, value) in applicationProperties)
        {
            headers[key] = value;
        }

        if (Activity.Current?.Id is { } traceparent)
            headers["traceparent"] = traceparent;

        if (Activity.Current?.TraceStateString is { Length: > 0 } tracestate)
            headers["tracestate"] = tracestate;

        var props = new BasicProperties
        {
            DeliveryMode = DeliveryModes.Persistent,
            Headers = headers
        };

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicPublishAsync(
                exchangeName,
                "",
                false,
                props,
                body,
                cancellationToken);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task Publish(ReadOnlyMemory<byte> body, MessageProperties messageProperties, CancellationToken cancellationToken)
    {
        ValidateMessageSize(body.Length);

        Dictionary<string, object?>? headers = null;

        if (messageProperties.CustomProperties.Count > 0)
        {
            headers = new Dictionary<string, object?>(messageProperties.CustomProperties.Count + 4);
            foreach (var (key, value) in messageProperties.CustomProperties)
            {
                headers[key] = value;
            }
        }

        if (messageProperties.RetryCount > 0)
            (headers ??= new Dictionary<string, object?>())[FlowlyMessageProperties.RetryCount] = messageProperties.RetryCount;

        if (!string.IsNullOrEmpty(messageProperties.RequeuedDeadLetterId))
            (headers ??= new Dictionary<string, object?>())[FlowlyMessageProperties.RequeuedDeadLetterId] = messageProperties.RequeuedDeadLetterId;

        if (messageProperties.ScheduledEnqueueTime.HasValue)
        {
            var delay = messageProperties.ScheduledEnqueueTime.Value - DateTimeOffset.UtcNow;
            (headers ??= new Dictionary<string, object?>())[FlowlyMessageProperties.ScheduledEnqueueTime] = (long)Math.Max(0, delay.TotalMilliseconds);
        }

        if (Activity.Current?.Id is { } traceparent)
            (headers ??= new Dictionary<string, object?>())["traceparent"] = traceparent;

        if (Activity.Current?.TraceStateString is { Length: > 0 } tracestate)
            (headers ??= new Dictionary<string, object?>())["tracestate"] = tracestate;

        var props = new BasicProperties
        {
            DeliveryMode = DeliveryModes.Persistent,
            Headers = headers ?? EmptyHeaders,
            MessageId = !string.IsNullOrEmpty(messageProperties.MessageId)
                ? messageProperties.MessageId
                : Guid.NewGuid().ToString()
        };

        if (!string.IsNullOrEmpty(messageProperties.CorrelationId))
            props.CorrelationId = messageProperties.CorrelationId;

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicPublishAsync(
                exchangeName,
                "",
                false,
                props,
                body,
                cancellationToken);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private void ValidateMessageSize(long actualBytes)
    {
        if (maxMessageSizeBytes.HasValue && actualBytes > maxMessageSizeBytes.Value)
            throw new MessageTooLargeException(exchangeName, actualBytes, maxMessageSizeBytes.Value);
    }

    public async ValueTask DisposeAsync()
    {
        await channel.CloseAsync();
        await channel.DisposeAsync();
    }
}