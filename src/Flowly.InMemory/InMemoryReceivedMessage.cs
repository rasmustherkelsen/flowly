using System.Text.Json;
using System.Threading.Channels;
using Flowly.Transport;

namespace Flowly.InMemory;

internal class InMemoryReceivedMessage<TMessage>(InMemoryEnvelope envelope, Channel<InMemoryEnvelope> deadLetterChannel) : IReceivedMessage<TMessage>
{
    public TMessage Body => field ??= DeserializeBody(envelope);

    public MessageProperties Properties { get; } = BuildProperties(envelope, null);

    public Task Complete(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task DeadLetter(string? reason = null, CancellationToken cancellationToken = default)
    {
        var dlqEnvelope = CreateDeadLetterEnvelope(envelope, reason);
        return deadLetterChannel.Writer.WriteAsync(dlqEnvelope, cancellationToken).AsTask();
    }

    internal static TMessage DeserializeBody(InMemoryEnvelope envelope)
        => envelope.OriginalMessage is TMessage original
            ? original
            : JsonSerializer.Deserialize<TMessage>(envelope.RawBody)
                ?? throw new InvalidOperationException($"Deserialized message body is null for type {typeof(TMessage).FullName}.");

    internal static MessageProperties BuildProperties(InMemoryEnvelope e, long? streamOffset)
    {
        e.ApplicationProperties.TryGetValue(FlowlyMessageProperties.RetryCount, out var rc);
        e.ApplicationProperties.TryGetValue("traceparent", out var tp);
        e.ApplicationProperties.TryGetValue("tracestate", out var ts);
        e.ApplicationProperties.TryGetValue(InMemoryConstants.SessionIdKey, out var sid);
        e.ApplicationProperties.TryGetValue(InMemoryConstants.CorrelationIdKey, out var cid);
        e.ApplicationProperties.TryGetValue(InMemoryConstants.ReplyToKey, out var replyTo);
        e.ApplicationProperties.TryGetValue(FlowlyMessageProperties.StartBefore, out var startBefore);
        e.ApplicationProperties.TryGetValue(FlowlyMessageProperties.SubmittedBy, out var submittedBy);
        e.ApplicationProperties.TryGetValue(FlowlyMessageProperties.RequeuedDeadLetterId, out var requeuedDeadLetterId);

        return new MessageProperties(
            e.MessageId,
            cid as string ?? string.Empty,
            RetryCount: rc is int i ? i : 0,
            Traceparent: tp as string,
            Tracestate: ts as string,
            SessionId: sid as string,
            ReplyTo: replyTo as string,
            StreamOffset: streamOffset)
        {
            CustomProperties = CustomMessageProperties.Read(e.ApplicationProperties!),
            StartBefore = StartBeforeProperty.Read(startBefore),
            SubmittedBy = submittedBy as string,
            RequeuedDeadLetterId = requeuedDeadLetterId as string
        };
    }

    private static InMemoryEnvelope CreateDeadLetterEnvelope(InMemoryEnvelope source, string? reason)
    {
        var props = new Dictionary<string, object>(source.ApplicationProperties);

        if (reason is not null)
            props[InMemoryConstants.DeadLetterReasonKey] = reason;

        return source with { ApplicationProperties = props };
    }
}