using Flowly.Transport;

namespace Flowly;

/// <summary>
///     Carrier for transport-level message metadata that accompanies every message through the Flowly pipeline.
///     Populated from broker application properties when a message is received and forwarded to
///     <see cref="IReceivedMessage{TMessage}.Properties" />, and constructed by the framework when sending.
/// </summary>
/// <param name="MessageId">The unique identifier assigned to this message by the broker or the sender.</param>
/// <param name="CorrelationId">An optional correlation identifier used to associate related messages.</param>
/// <param name="SessionId">
///     The session identifier for session-based queues. Required for execution-lane (recurring job) queues.
/// </param>
/// <param name="RetryCount">
///     The current retry attempt number. Stored in the <c>flowly-retry-count</c> application property and incremented
///     by the framework on each re-publish.
/// </param>
/// <param name="ScheduledEnqueueTime">
///     When set, the broker will not deliver the message before this UTC time. Used by the retry delay mechanism.
/// </param>
/// <param name="Traceparent">
///     The W3C traceparent header value, propagated to enable distributed tracing across message boundaries.
/// </param>
/// <param name="Tracestate">
///     The W3C tracestate header value, propagated alongside <paramref name="Traceparent" />.
/// </param>
/// <param name="ReplyTo">
///     The name of the reply queue to which the call handler should send its response. Set by the Flowly
///     infrastructure when sending a call message via <see cref="IMessageCaller" />; read by
///     <c>CallMessageHandlingStrategy</c> to route the response back to the originating caller.
/// </param>
/// <param name="StreamOffset">
///     The numeric offset of this message within its stream. Only populated for messages delivered by a
///     stream-capable transport (<see langword="null" /> otherwise). Used internally to persist a
///     <see cref="MessageStreamCheckpoint{TMessage}" /> position after a batch is successfully processed.
/// </param>
/// <param name="PartitionKey">
///     The partition-routing key supplied to <see cref="IMessageRecorder.Record{TMessage}" /> when recording onto a
///     partitioned stream. Used only at send time to select a partition (via a transport-specific hash) — not
///     retained on the delivered message. <see langword="null" /> selects a partition via round-robin.
/// </param>
/// <param name="DeliveryCount">
///     The broker's native delivery/attempt count for this message, where the transport exposes one. This is
///     distinct from <paramref name="RetryCount" />, which is Flowly's own application-level counter — this value
///     reflects how many times the underlying broker has attempted to deliver the message, independent of Flowly's
///     retry mechanism. <see langword="null" /> for transports/receive paths that don't expose it, which today is
///     every receive path except Azure Service Bus.
/// </param>
public record MessageProperties(
    string MessageId,
    string CorrelationId,
    string? SessionId = null,
    int RetryCount = 0,
    DateTimeOffset? ScheduledEnqueueTime = null,
    string? Traceparent = null,
    string? Tracestate = null,
    string? ReplyTo = null,
    long? StreamOffset = null,
    string? PartitionKey = null,
    int? DeliveryCount = null)
{
    /// <summary>
    ///     Application-defined key/value pairs that travel with the message from the sender to the receiver, mapped to the
    ///     transport's native concept (RabbitMQ headers, Azure Service Bus application properties, Azure Event Hubs event
    ///     properties, InMemory envelope properties). Set by the sender through the <c>customProperties</c> parameter of
    ///     <see cref="IMessageSender" />, <see cref="IMessageRecorder" />, <see cref="IEventSender" /> and
    ///     <see cref="IMessageCaller" /> (and <c>IJobMessageSender</c>), and read here by handlers and handler steps. Empty,
    ///     never <see langword="null" />, when the message carries none. Keys that Flowly reserves (see
    ///     <see cref="CustomMessageProperties.IsReserved" />) are never present. Retries and dead letter requeues carry the
    ///     pairs along unchanged; a call handler's reply does not. The values are not authenticated: anyone who can publish to
    ///     the destination can set any value, so do not treat them as proof of identity unless the application signs them.
    /// </summary>
    public IReadOnlyDictionary<string, string> CustomProperties { get; init; } = CustomMessageProperties.Empty;

    /// <summary>
    ///     The time before which a job message must start, set by Flowly on job messages queued through
    ///     <c>IJobMessageSender.QueueJob</c> from the job contract's <c>JobStartTimeoutAttribute</c> (one day by default) and
    ///     carried in the reserved <see cref="FlowlyMessageProperties.StartBefore" /> property. A job receiver that gets the
    ///     message on its first delivery after this time does not run the handler and reports the job failed instead.
    ///     <see langword="null" /> for every other message and for job messages queued by an older Flowly version. Retries
    ///     carry the value along unchanged.
    /// </summary>
    public DateTimeOffset? StartBefore { get; init; }

    /// <summary>
    ///     Who submitted the job this message belongs to, set by Flowly on job messages queued through
    ///     <c>IJobMessageSender.QueueJob</c> with a <c>JobSubmitOptions.SubmittedBy</c> value or a value supplied by a registered
    ///     <c>IJobSubmitterIdentityProvider</c>, and carried in the reserved <see cref="FlowlyMessageProperties.SubmittedBy" />
    ///     property by the RabbitMQ, Azure Service Bus and InMemory transports. <see langword="null" /> when no submitter was
    ///     given, for every other message and for job messages queued by an older Flowly version. Retries carry the value along
    ///     unchanged. The value is not authenticated: anyone who can publish to the queue can set any value.
    /// </summary>
    public string? SubmittedBy { get; init; }

    /// <summary>
    ///     The identifier of the dead letter record this message was requeued from, set by Flowly when a dead-lettered message
    ///     is requeued through <c>IDeadLetterService.Requeue</c> and carried in the reserved
    ///     <see cref="FlowlyMessageProperties.RequeuedDeadLetterId" /> property by the RabbitMQ, Azure Service Bus and InMemory
    ///     transports. Preserved across retries so that Flowly can remove the tracked dead letter record once the requeued
    ///     message succeeds or replace it if the message is dead-lettered again. <see langword="null" /> for messages that were
    ///     not requeued from a dead letter store.
    /// </summary>
    public string? RequeuedDeadLetterId { get; init; }

    /// <summary>
    ///     <see langword="true" /> when the broker reports that it delivered this message before (the RabbitMQ
    ///     <c>redelivered</c> flag on messages received one at a time from a queue, or an Azure Service Bus
    ///     <see cref="DeliveryCount" /> above 1), for example after the receiver that held it stopped without acknowledging it.
    ///     Always <see langword="false" /> where the transport does not report redeliveries: the InMemory transport, and RabbitMQ
    ///     batch, stream and dead letter deliveries. Unlike <see cref="RetryCount" />, it does not count Flowly's own
    ///     retries, which are new messages.
    /// </summary>
    public bool Redelivered { get; init; }

    /// <summary>
    ///     A default empty <see cref="MessageProperties" /> instance with empty strings for required fields. Used as a
    ///     placeholder in contexts where real properties are not available.
    /// </summary>
    public static readonly MessageProperties Empty = new(string.Empty, string.Empty, string.Empty);
}