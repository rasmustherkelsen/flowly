namespace Flowly.Jobs;

/// <summary>
///     Options for queueing a job with <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, JobSubmitOptions, CancellationToken)" />:
///     who submitted it, which group of jobs it belongs to, and custom properties delivered with the job message. Every
///     property is optional; <see langword="null" /> means not set. The values are validated before anything is sent and
///     are never shortened.
/// </summary>
public sealed class JobSubmitOptions
{
    /// <summary>The maximum length of <see cref="CorrelationId" />: 128 characters.</summary>
    public const int CorrelationIdMaxLength = 128;

    /// <summary>The maximum length of <see cref="SubmittedBy" />: 256 characters.</summary>
    public const int SubmittedByMaxLength = 256;

    /// <summary>
    ///     Identifies the group of jobs this job belongs to, for example one value for all 100 "update contact" jobs a user
    ///     queued in one action. Use one new value per batch; a group is the combination of the correlation id and the job
    ///     type. Stored with the job, sent as the transport's native correlation id of the job message and readable by the
    ///     handler from <see cref="IJobMessageContext{T}.CorrelationId" />. At most <see cref="CorrelationIdMaxLength" />
    ///     characters of printable ASCII (the characters from space to <c>~</c>), not empty or whitespace, because RabbitMQ limits the
    ///     correlation id to 255 bytes. <see langword="null" /> means the job has no correlation id.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    ///     Who submitted the job: a value that is unique and never reused for another user, such as the user's object id, not
    ///     an e-mail address, user principal name or display name. Stored with the job, sent as the reserved
    ///     <c>flowly-submitted-by</c> message property and readable by the handler from
    ///     <see cref="IJobMessageContext{T}.SubmittedBy" />. At most <see cref="SubmittedByMaxLength" /> characters, not empty
    ///     or whitespace, and without control characters. When <see langword="null" />, a registered <see cref="IJobSubmitterIdentityProvider" /> supplies
    ///     the value; an explicit value always wins. The value is not authenticated and may be personal data.
    /// </summary>
    public string? SubmittedBy { get; init; }

    /// <summary>
    ///     Optional application-defined string key/value pairs delivered with the job message and readable by the handler in
    ///     the <see cref="MessageProperties.CustomProperties" /> of <see cref="IJobMessageContext{T}.Properties" />. Keys
    ///     starting with <c>flowly-</c> and the keys <c>traceparent</c> and <c>tracestate</c> are reserved. The values are not
    ///     authenticated.
    /// </summary>
    public IReadOnlyDictionary<string, string>? CustomProperties { get; init; }
}
