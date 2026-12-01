using Microsoft.Extensions.Logging;

namespace Flowly.Transport;

/// <summary>
///     Defines the per-message handling strategy used by message processing background services. Flowly ships two
///     built-in implementations: <c>StandardMessageHandlingStrategy</c> for regular handlers and
///     <c>JobMessageHandlingStrategy</c> for job handlers that require state tracking. Implement this interface to
///     introduce custom cross-cutting behaviour (e.g. a custom retry mechanism or audit trail) for a specific message
///     type.
/// </summary>
/// <typeparam name="TMessage">The message type this strategy handles. Must be a reference type.</typeparam>
public interface IMessageHandlingStrategy<TMessage> where TMessage : class
{
    /// <summary>
    ///     Executes the main message handling logic for the supplied <paramref name="receivedMessage" />. The background
    ///     service calls this method for every message dispatched by <see cref="IMessageBusProcessor{TMessage}" />. On
    ///     success, the implementation is responsible for completing the message via
    ///     <see cref="IReceivedMessage{TMessage}.Complete" />. On transient failure the implementation should
    ///     re-publish the message with an updated retry count (or dead-letter it if retries are exhausted) and then
    ///     complete the original message so that it does not re-appear on the queue.
    /// </summary>
    /// <param name="receivedMessage">The message received from the transport.</param>
    /// <param name="serviceProvider">A scoped <see cref="IServiceProvider" /> for this message's processing scope.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to abort processing.</param>
    Task HandleMessage(IReceivedMessage<TMessage> receivedMessage, IServiceProvider serviceProvider, CancellationToken cancellationToken);

    /// <summary>
    ///     Called by the background service after a failed message has been re-published for a retry and the original message
    ///     has been completed, so a slow implementation cannot cause the original to be delivered again. It is not called when
    ///     the message succeeds, is rejected or has exhausted its retries, and a process that ends in between never calls it.
    ///     Implementations can use it to record that the message is waiting (job handlers report the job alive until the
    ///     scheduled time, so that it is not taken for hung while it waits). An exception from this method, including a
    ///     cancellation, is logged and otherwise ignored, because the delivery has already been handled. Do not complete or
    ///     dead-letter the message here. The default implementation does nothing.
    /// </summary>
    /// <param name="receivedMessage">The message that failed, has been completed and is going to be retried.</param>
    /// <param name="scheduledTime">The time at which the retry is scheduled to become available on the queue.</param>
    /// <param name="serviceProvider">A scoped <see cref="IServiceProvider" /> for this message's processing scope.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to abort the operation.</param>
    /// <returns>A <see cref="Task" /> that completes when the strategy has reacted to the scheduled retry.</returns>
    Task OnRetryScheduled(IReceivedMessage<TMessage> receivedMessage, DateTimeOffset scheduledTime, IServiceProvider serviceProvider, CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    ///     Called by the background service when the body of <paramref name="receivedMessage" /> cannot be deserialized,
    ///     just before it dead-letters the message. The handler is not called and the message is not retried. Implementations
    ///     can use it to record the failure (job handlers report the job failed at once). Do not read
    ///     <see cref="IReceivedMessage{TMessage}.Body" />, and do not complete or dead-letter the message here. An exception
    ///     from this method is logged and the message is dead-lettered anyway. The default implementation does nothing.
    /// </summary>
    /// <param name="receivedMessage">The message whose body could not be deserialized; its properties can still be read.</param>
    /// <param name="exception">The exception thrown while deserializing the body.</param>
    /// <param name="serviceProvider">A scoped <see cref="IServiceProvider" /> for this message's processing scope.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to abort the operation.</param>
    /// <returns>A <see cref="Task" /> that completes when the strategy has reacted to the unreadable message.</returns>
    Task OnMessageUnreadable(IReceivedMessage<TMessage> receivedMessage, Exception exception, IServiceProvider serviceProvider, CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    ///     Called by the background service after all retry attempts have been exhausted, or immediately when the failure
    ///     is non-retryable (a <see cref="MessageRejectedException" /> or an exception type registered with
    ///     <see cref="FlowlyOptions.NonRetryable{TException}" />). Implementations should perform
    ///     any final cleanup (e.g. mark a job as failed, write a telemetry event) and then dead-letter or complete the
    ///     message.
    /// </summary>
    /// <param name="receivedMessage">The message that could not be processed after all retries, or that was rejected.</param>
    /// <param name="exception">The last exception thrown during message handling.</param>
    /// <param name="serviceProvider">A scoped <see cref="IServiceProvider" /> for this message's processing scope.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to abort the operation.</param>
    Task OnRetriesExhausted(IReceivedMessage<TMessage> receivedMessage, Exception exception, IServiceProvider serviceProvider, CancellationToken cancellationToken);

    /// <summary>
    ///     Called by the background service when a broker-level <see cref="ErrorDetails" /> event is received from
    ///     <see cref="IMessageBusProcessor{TMessage}.ProcessError" />. Implementations should log the error and perform
    ///     any necessary recovery actions.
    /// </summary>
    /// <param name="logger">The logger to use for recording the error.</param>
    /// <param name="serviceProvider">A scoped <see cref="IServiceProvider" /> available at the time of the error.</param>
    /// <param name="errorDetails">Details of the broker-level error, including the exception and endpoint.</param>
    Task OnMessageHandlingError(ILogger logger, IServiceProvider serviceProvider, ErrorDetails errorDetails);
}