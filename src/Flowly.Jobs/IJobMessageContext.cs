using Flowly.Jobs.Model;

namespace Flowly.Jobs;

/// <summary>
///     Context passed to <see cref="JobHandler{TMessage}.Handle" /> when processing a job message. Provides access to the
///     message, the identifier of the job instance, the transport-level properties of the delivery, a cancellation token,
///     and a method to save state related to the job.
/// </summary>
/// <remarks>
///     <see cref="JobId" /> and <see cref="Properties" /> have default implementations, so an implementation of this
///     interface that does not declare them, such as a test double, still compiles. The context Flowly passes to a job
///     handler always provides the real values.
/// </remarks>
/// <typeparam name="T">The type of the job message being processed.</typeparam>
public interface IJobMessageContext<T>
{
    /// <summary>
    ///     The job message being processed. This property provides access to the message that triggered the job, allowing the
    ///     handler to read any necessary information from it to perform the required processing.
    /// </summary>
    T Message { get; }

    /// <summary>
    ///     The identifier of the job instance being processed: the same <see cref="Model.JobId" /> that
    ///     <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, CancellationToken, IReadOnlyDictionary{string, string})" /> returned to the sender. It stays the same when the job is
    ///     retried, so it identifies the job across all of its attempts.
    /// </summary>
    /// <exception cref="NotSupportedException">
    ///     The implementation does not provide a job identifier. Never thrown by the context Flowly passes to a job handler; it
    ///     comes from the default implementation, used by implementations of this interface that do not declare the property.
    /// </exception>
    JobId JobId => throw new NotSupportedException($"'{GetType()}' does not provide a job identifier. Implement the {nameof(JobId)} property of IJobMessageContext<T> to make it available.");

    /// <summary>
    ///     The transport-level <see cref="MessageProperties" /> of the delivery being processed, such as the retry count and the
    ///     application-defined <see cref="MessageProperties.CustomProperties" /> the sender attached through the
    ///     <c>customProperties</c> parameter of <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, CancellationToken, IReadOnlyDictionary{string, string})" />. The custom properties are
    ///     not authenticated and must not be treated as proof of identity. The default implementation, used by implementations
    ///     of this interface that do not declare the property, returns <see cref="MessageProperties.Empty" />, which has no
    ///     custom properties.
    /// </summary>
    MessageProperties Properties => MessageProperties.Empty;

    /// <summary>
    ///     Who submitted the job, as given in <see cref="JobSubmitOptions.SubmittedBy" /> or supplied by the sender's
    ///     <see cref="IJobSubmitterIdentityProvider" />, or <see langword="null" /> when the job has no submitter. Recurring jobs
    ///     store neither value. Pass it on in <see cref="JobSubmitOptions.SubmittedBy" /> when the handler queues further jobs on the
    ///     same user's behalf; nothing carries it along implicitly. Read from <see cref="MessageProperties.SubmittedBy" /> of
    ///     <see cref="Properties" />. The value is not authenticated: anyone who can publish to the queue can set any value.
    /// </summary>
    string? SubmittedBy => Properties.SubmittedBy;

    /// <summary>
    ///     The group of jobs this job belongs to, as given in <see cref="JobSubmitOptions.CorrelationId" />, or
    ///     <see langword="null" /> when the job has none. Pass it on in
    ///     <see cref="JobSubmitOptions.CorrelationId" /> when the handler queues further jobs of the same group; nothing carries
    ///     it along implicitly. Read from <see cref="MessageProperties.CorrelationId" /> of <see cref="Properties" />.
    /// </summary>
    string? CorrelationId => string.IsNullOrEmpty(Properties.CorrelationId) ? null : Properties.CorrelationId;

    /// <summary>
    ///     A cancellation token that can be used to signal cancellation of the job processing. This allows the job handler to
    ///     gracefully stop processing if a cancellation request is made, ensuring that any necessary cleanup can be performed
    ///     and resources can be released appropriately.
    /// </summary>
    CancellationToken CancellationToken { get; }

    /// <summary>
    ///     Saves state related to the job. This can be used to persist any relevant information that may be needed for future
    ///     processing or auditing purposes.
    /// </summary>
    /// <param name="state">
    ///     The state to be saved. This can include any data necessary for the job's execution or for auditing
    ///     purposes.
    /// </param>
    /// <typeparam name="TState">The type of the state object to be saved.</typeparam>
    /// <returns>A task representing the asynchronous operation of saving the state.</returns>
    Task SaveState<TState>(TState state) where TState : class;
}