using Flowly.Jobs.Model;

namespace Flowly.Jobs;

/// <summary>
///     Sends job messages to the message broker and returns a <see cref="JobId" /> that can be used to track execution
///     progress via <see cref="IJobTrackingService" />. Resolved from the DI container after calling
///     <see cref="SubmitterRegistrationExtensions.AddJobSubmitter{TMessage}" /> on the Flowly builder.
/// </summary>
public interface IJobMessageSender
{
    /// <summary>
    ///     Enqueues a job message of type <typeparamref name="TMessage" /> and returns the <see cref="JobId" /> assigned
    ///     to the new job instance. The job is created in the <c>Created</c> state in the tracking database and
    ///     transitions to <c>Started</c> when the <see cref="JobHandler{TMessage}" /> picks it up. The handler reads the same
    ///     identifier from <see cref="IJobMessageContext{T}.JobId" />. When telemetry is enabled and something listens to the Flowly
    ///     activity source, a <c>flowly.send</c> producer span covers the submission, including the internal message that creates the
    ///     job record, whose span is its child and follows its sampling decision. When that span is started, it carries the tags of a
    ///     message implementing <c>IOpenTelemetryTagsProvider</c>, which are evaluated before anything is sent, so an exception thrown
    ///     by the tag code reaches the caller and no job is created; when no span is started, the tag code does not run. On the first
    ///     delivery the span is the parent of the job handler's span.
    /// </summary>
    /// <param name="message">The job message to enqueue. Must implement <see cref="IJobMessage" />.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the send operation.</param>
    /// <param name="customProperties">
    ///     Optional application-defined string key/value pairs delivered with the job message and readable by the handler in
    ///     the <see cref="MessageProperties.CustomProperties" /> of <see cref="IJobMessageContext{T}.Properties" />. Keys starting
    ///     with <c>flowly-</c> and the keys <c>traceparent</c> and <c>tracestate</c> are reserved. The values are not authenticated.
    /// </param>
    /// <typeparam name="TMessage">The job message type. Must implement <see cref="IJobMessage" />.</typeparam>
    /// <returns>
    ///     A <see cref="JobId" /> that uniquely identifies the queued job and can be used to query its state via
    ///     <see cref="IJobTrackingService" />.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="customProperties" /> contains an empty or reserved key or a null value.</exception>
    Task<JobId> QueueJob<TMessage>(
        TMessage message,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? customProperties = null) where TMessage : IJobMessage;

    /// <summary>
    ///     Triggers an immediate execution of the recurring job identified by <paramref name="jobId" />, bypassing the
    ///     normal CRON schedule. Used to manually start or re-run a recurring job on demand.
    /// </summary>
    /// <param name="jobId">The identifier of the recurring job to trigger.</param>
    Task StartRecurringJob(Guid jobId);
}