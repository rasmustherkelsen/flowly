namespace Flowly.Transport;

/// <summary>
///     Contains constant string values for message properties used by Flowly, such as retry count, target subscription,
///     and scheduled enqueue time. These properties are used to store metadata about messages being processed by Flowly,
///     such as how many times a message has been retried, which subscription it is targeting, and when it is scheduled to
///     be enqueued for processing.
/// </summary>
public static class FlowlyMessageProperties
{
    /// <summary>
    ///     The key prefix reserved for properties Flowly writes itself (for example <see cref="RetryCount" /> and
    ///     <see cref="TargetSubscription" />). Application-defined keys in <see cref="MessageProperties.CustomProperties" />
    ///     cannot start with it, compared ignoring case.
    /// </summary>
    public const string ReservedPrefix = "flowly-";

    /// <summary>
    ///     The name of the property carrying the W3C <c>traceparent</c> value. Reserved: it cannot be used as a custom
    ///     property key.
    /// </summary>
    public const string Traceparent = "traceparent";

    /// <summary>
    ///     The name of the property carrying the W3C <c>tracestate</c> value. Reserved: it cannot be used as a custom
    ///     property key.
    /// </summary>
    public const string Tracestate = "tracestate";

    /// <summary>
    ///     The name of the message property used to store the retry count for a message. This is used by Flowly to track how
    ///     many times a message has been retried. When a message is processed and fails, Flowly can increment this property to
    ///     keep track of how many times the message has been retried. This can be used to implement retry policies, such as
    ///     giving up after a certain number of retries or applying different handling logic based on the retry count.
    /// </summary>
    public const string RetryCount = "flowly-retry-count";

    /// <summary>
    ///     The name of the message property used to store the target subscription for a message. This is used by Flowly to
    ///     determine which subscription a message is targeting. When a message is processed, Flowly can check this property to
    ///     determine which subscription the message is intended for. This can be used to route messages to different handlers
    ///     or to implement different processing logic based on the target subscription.
    /// </summary>
    public const string TargetSubscription = "flowly-target-subscription";

    /// <summary>
    ///     The name of the message property used to store the scheduled enqueue time for a message. This is used by Flowly to
    ///     determine when a message is scheduled to be enqueued for processing. When a message is scheduled to be processed at
    ///     a future time, Flowly can set this property to indicate when the message should be enqueued. This can be used to
    ///     implement delayed processing or to schedule messages for processing at specific times.
    /// </summary>
    public const string ScheduledEnqueueTime = "flowly-scheduled-enqueue-time";

    /// <summary>
    ///     The name of the message property that carries <see cref="MessageProperties.StartBefore" />, the time before which
    ///     a job message must start, as Unix time in milliseconds (UTC).
    /// </summary>
    public const string StartBefore = "flowly-start-before";

    /// <summary>
    ///     The name of the message property that carries <see cref="MessageProperties.SubmittedBy" />, who submitted the job a
    ///     job message belongs to, as a string.
    /// </summary>
    public const string SubmittedBy = "flowly-submitted-by";

    /// <summary>
    ///     The name of the message property that carries <see cref="MessageProperties.RequeuedDeadLetterId" />, the original
    ///     dead letter message identifier when a dead-lettered message is requeued back to its queue or topic subscription.
    /// </summary>
    public const string RequeuedDeadLetterId = "flowly-requeued-dead-letter-id";
}
