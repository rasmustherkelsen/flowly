namespace Flowly;

/// <summary>
///     Options for tracking the lifecycle of dead letter messages, including when to delete requeued and dead-lettered
///     messages.
/// </summary>
public class DeadLetterTrackingOptions
{
    /// <summary>
    ///     The duration after which requeued messages that have not yet been removed (for example, when consumed by a
    ///     non-Flowly or older consumer, or when a completion notification was lost) should be automatically deleted from the
    ///     tracking store. Requeued messages handled by Flowly are removed automatically once they succeed or are
    ///     dead-lettered again. If null, orphaned requeued records are not automatically deleted by age.
    /// </summary>
    public TimeSpan? DeleteRequeuedMessagesAfter { get; set; }

    /// <summary>
    ///     The duration after which dead-lettered messages should be automatically deleted from the tracking store. If null,
    ///     dead-lettered messages will not be automatically deleted.
    /// </summary>
    public TimeSpan? DeleteDeadLetteredMessagesAfter { get; set; }
}