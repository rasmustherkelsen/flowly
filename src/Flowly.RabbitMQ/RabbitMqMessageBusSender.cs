using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using RabbitMQ.Client;

namespace Flowly.RabbitMQ;

internal class RabbitMqMessageBusSender(string queueName, IChannel channel, long? maxMessageSizeBytes, StreamQueueManifest? streamQueueManifest = null) : IMessageBusSender, IAsyncDisposable
{
    private static readonly IDictionary<string, object?> EmptyHeaders = FrozenDictionary<string, object?>.Empty;

    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly PartitionRoundRobin _roundRobin = new();
    private string? _retryRoutingKey;
    private string[]? _partitionRoutingKeys;

    public async Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        await CommonSend(body, messageProperties, cancellationToken);
    }

    public async Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default)
    {
        await CommonSend(ReadOnlyMemory<byte>.Empty, messageProperties, cancellationToken);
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
            MessageId = Guid.NewGuid().ToString(),
            Headers = headers
        };

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicPublishAsync(
                "",
                queueName,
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

    private async Task CommonSend(ReadOnlyMemory<byte> body, MessageProperties messageProperties, CancellationToken cancellationToken)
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

        if (messageProperties.StartBefore is { } startBefore)
            (headers ??= new Dictionary<string, object?>())[FlowlyMessageProperties.StartBefore] = StartBeforeProperty.ToValue(startBefore);

        if (messageProperties.SubmittedBy is { } submittedBy)
            (headers ??= new Dictionary<string, object?>())[FlowlyMessageProperties.SubmittedBy] = submittedBy;

        if (!string.IsNullOrEmpty(messageProperties.RequeuedDeadLetterId))
            (headers ??= new Dictionary<string, object?>())[FlowlyMessageProperties.RequeuedDeadLetterId] = messageProperties.RequeuedDeadLetterId;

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

        if (!string.IsNullOrEmpty(messageProperties.ReplyTo))
            props.ReplyTo = messageProperties.ReplyTo;

        string exchange;
        string routingKey;
        var partitionCount = streamQueueManifest?.GetPartitionCount(queueName);

        if (partitionCount is { } count)
        {
            exchange = queueName;
            routingKey = GetPartitionRoutingKey(ResolvePartition(messageProperties.PartitionKey, count), count);
        }
        else if (messageProperties.ScheduledEnqueueTime.HasValue)
        {
            var delay = messageProperties.ScheduledEnqueueTime.Value - DateTimeOffset.UtcNow;
            var delayMs = Math.Max(1L, (long)delay.TotalMilliseconds);
            props.Expiration = delayMs.ToString();
            exchange = "";
            routingKey = _retryRoutingKey ??= $"{queueName}.retry";
        }
        else if (!string.IsNullOrEmpty(messageProperties.SessionId))
        {
            exchange = "";
            routingKey = RabbitMqExecutionLaneQueueName.Build(queueName, messageProperties.SessionId);
        }
        else
        {
            exchange = "";
            routingKey = queueName;
        }

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicPublishAsync(
                exchange,
                routingKey,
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

    private string GetPartitionRoutingKey(int partition, int partitionCount)
    {
        var keys = _partitionRoutingKeys;
        if (keys is null || keys.Length != partitionCount)
        {
            keys = new string[partitionCount];
            for (var i = 0; i < partitionCount; i++)
            {
                keys[i] = i.ToString();
            }

            _partitionRoutingKeys = keys;
        }

        return keys[partition];
    }

    private int ResolvePartition(string? partitionKey, int partitionCount)
    {
        if (partitionKey is null)
            return _roundRobin.Next(partitionCount);

        return PartitionKeyHasher.Resolve(partitionKey, partitionCount);
    }

    private void ValidateMessageSize(long actualBytes)
    {
        if (maxMessageSizeBytes.HasValue && actualBytes > maxMessageSizeBytes.Value)
            throw new MessageTooLargeException(queueName, actualBytes, maxMessageSizeBytes.Value);
    }

    public async ValueTask DisposeAsync()
    {
        await channel.CloseAsync();
        await channel.DisposeAsync();
    }
}