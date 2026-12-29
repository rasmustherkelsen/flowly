using System.Text;
using System.Text.Json;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ;

internal class RabbitMqReceivedMessage<TMessage>(IChannel channel, BasicDeliverEventArgs args, bool autoAck = false, bool isStreamDelivery = false) : IReceivedMessage<TMessage>
{
    // RabbitMQ.Client only guarantees args.Body is valid for the duration of the ReceivedAsync callback that
    // delivered it — it must be copied before use outside that scope. This type is read outside that scope
    // whenever a consumer defers processing (e.g. MessageStreamProcessingBackgroundService accumulating a batch),
    // so the bytes are copied eagerly here rather than read lazily from args.Body later.
    private readonly byte[] _bodyBytes = args.Body.ToArray();
    private TMessage? _body;

    public TMessage Body => _body
        ??= JsonSerializer.Deserialize<TMessage>(_bodyBytes)
            ?? throw new InvalidOperationException($"Deserialized message body is null for type {typeof(TMessage).FullName}.");

    public MessageProperties Properties { get; } = new(
        args.BasicProperties.MessageId ?? string.Empty,
        args.BasicProperties.CorrelationId ?? string.Empty,
        RetryCount: GetRetryCount(args.BasicProperties),
        Traceparent: GetStringHeader(args.BasicProperties, "traceparent"),
        Tracestate: GetStringHeader(args.BasicProperties, "tracestate"),
        ReplyTo: string.IsNullOrEmpty(args.BasicProperties.ReplyTo) ? null : args.BasicProperties.ReplyTo,
        StreamOffset: StreamOffsetHeader.Read(args.BasicProperties))
    {
        CustomProperties = RabbitMqCustomProperties.Read(args.BasicProperties.Headers),
        StartBefore = GetStartBefore(args.BasicProperties),
        SubmittedBy = GetStringHeader(args.BasicProperties, FlowlyMessageProperties.SubmittedBy),
        RequeuedDeadLetterId = GetStringHeader(args.BasicProperties, FlowlyMessageProperties.RequeuedDeadLetterId),
        Redelivered = args.Redelivered
    };

    public async Task Complete(CancellationToken cancellationToken = default)
    {
        if (autoAck || IsStreamDeliveryOfAClosedChannel) return;

        try
        {
            await channel.BasicAckAsync(args.DeliveryTag, false, cancellationToken);
        }
        catch (AlreadyClosedException) when (isStreamDelivery)
        {
        }
    }

    private bool IsStreamDeliveryOfAClosedChannel => isStreamDelivery && channel.IsClosed;

    public Task DeadLetter(string? reason = null, CancellationToken cancellationToken = default)
    {
        if (autoAck) return Task.CompletedTask;
        return channel.BasicNackAsync(args.DeliveryTag, false, false, cancellationToken).AsTask();
    }

    private static int GetRetryCount(IReadOnlyBasicProperties properties)
    {
        if (properties.Headers is null) return 0;
        if (!properties.Headers.TryGetValue(FlowlyMessageProperties.RetryCount, out var rc)) return 0;
        return rc switch
        {
            int i => i,
            long l => (int)l,
            byte[] b => Utf8HeaderParser.TryParseInt32(b, out var parsed) ? parsed : 0,
            _ => 0
        };
    }

    private static DateTimeOffset? GetStartBefore(IReadOnlyBasicProperties properties)
        => properties.Headers is not null && properties.Headers.TryGetValue(FlowlyMessageProperties.StartBefore, out var value)
            ? StartBeforeProperty.Read(value)
            : null;

    private static string? GetStringHeader(IReadOnlyBasicProperties properties, string key)
    {
        if (properties.Headers is null) return null;
        if (!properties.Headers.TryGetValue(key, out var value)) return null;

        return value switch
        {
            string s => s,
            byte[] b => Encoding.UTF8.GetString(b),
            _ => null
        };
    }
}

internal class RabbitMqUntypedReceivedMessage(BasicDeliverEventArgs args) : IReceivedMessage
{
    public TBody GetBody<TBody>()
    {
        return JsonSerializer.Deserialize<TBody>(args.Body.Span)
               ?? throw new InvalidOperationException($"Deserialized message body is null for type {typeof(TBody).FullName}.");
    }

    public MessageProperties Properties { get; } = new(
        args.BasicProperties.MessageId ?? string.Empty,
        args.BasicProperties.CorrelationId ?? string.Empty)
    {
        CustomProperties = RabbitMqCustomProperties.Read(args.BasicProperties.Headers)
    };
}