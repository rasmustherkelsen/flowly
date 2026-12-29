namespace Flowly.DeadLetters;

/// <summary>
///     Represents a dead-lettered message that has been captured and persisted by Flowly's dead letter tracking system.
///     A dead letter arises when a message cannot be successfully processed after all retry attempts are exhausted.
/// </summary>
public interface IDeadLetter
{
    /// <summary>
    ///     The unique identifier of the message, as assigned by the broker.
    /// </summary>
    string MessageId { get; }

    /// <summary>
    ///     The name of the transport provider (as registered, for example in <c>UseRabbitMq(name)</c>) the message was dead-lettered on.
    ///     The same queue or topic name can exist on two providers, so the provider together with <see cref="QueueName"/> (and
    ///     <see cref="SubscriptionName"/>) identifies the source, and a requeue publishes to this provider.
    ///     <see langword="null"/> for a record written before the provider was tracked and not backfilled yet; such a record is requeued to the
    ///     provider registered for its queue, or the primary provider. The default implementation returns <see langword="null"/>, so custom
    ///     implementations that do not track the provider keep working.
    /// </summary>
    string? ProviderName => null;

    /// <summary>
    ///     The name of the queue the message was dead-lettered from.
    ///     For event subscription dead letters this holds the topic name; see <see cref="SubscriptionName"/>.
    /// </summary>
    string QueueName { get; }

    /// <summary>
    ///     The name of the event subscription the message was dead-lettered from.
    ///     Only set for event subscription dead letters; <see langword="null"/> for regular queue dead letters.
    ///     When set, <see cref="QueueName"/> holds the topic name.
    /// </summary>
    string? SubscriptionName { get; }

    /// <summary>
    ///     The raw message body exactly as it was stored on the broker dead letter queue.
    ///     It is never changed, not even when the message is requeued with a replacement body; see <see cref="ReplacementMessageBody"/>.
    /// </summary>
    string MessageBody { get; }

    /// <summary>
    ///     The application properties of the message serialized as a JSON string.
    ///     Includes broker metadata and any Flowly-specific properties such as retry counts.
    /// </summary>
    string MessageProperties { get; }

    /// <summary>
    ///     The timestamp at which the message was moved to the dead letter queue by the broker.
    /// </summary>
    DateTimeOffset DeadLetteredAt { get; }

    /// <summary>
    ///     The broker-provided reason for dead-lettering the message (e.g. <c>MaxDeliveryCountExceeded</c>).
    ///     <see langword="null"/> when the broker did not supply a reason.
    /// </summary>
    string? DeadLetterReason { get; }

    /// <summary>
    ///     A detailed error description provided by the broker when the message was dead-lettered.
    ///     <see langword="null"/> when no error description was provided.
    /// </summary>
    string? DeadLetterErrorDescription { get; }

    /// <summary>
    ///     The current lifecycle status of this dead letter record.
    ///     Starts as <see cref="DeadLetterStatus.Pending"/> and transitions to
    ///     <see cref="DeadLetterStatus.Requeued"/> while the republished message is in flight. Once the requeued message
    ///     succeeds the record is removed from the store, and if it is dead-lettered again it is replaced by a new
    ///     <see cref="DeadLetterStatus.Pending"/> record.
    /// </summary>
    DeadLetterStatus Status { get; }

    /// <summary>
    ///     The timestamp at which this message was requeued back to its original queue or topic.
    ///     <see langword="null"/> when the message has not yet been requeued.
    /// </summary>
    DateTimeOffset? RequeuedAt { get; }

    /// <summary>
    ///     An optional identifier of the person or process that requeued this message.
    ///     <see langword="null"/> when the message has not been requeued or no requester identity was supplied.
    /// </summary>
    string? RequeuedBy { get; }

    /// <summary>
    ///     The replacement body the message was requeued with, exactly as it was republished to its original queue or topic.
    ///     <see langword="null"/> when the message has not been requeued or was requeued with the stored <see cref="MessageBody"/> as it was.
    ///     It is only recorded after the republish succeeded, and the original <see cref="MessageBody"/> is kept next to it as the audit trail.
    ///     The default implementation returns <see langword="null"/>, so custom implementations that do not track replacement bodies keep working.
    /// </summary>
    string? ReplacementMessageBody => null;
}
