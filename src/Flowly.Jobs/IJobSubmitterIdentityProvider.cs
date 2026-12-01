namespace Flowly.Jobs;

/// <summary>
///     Supplies who submits a job when the caller of <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, JobSubmitOptions, CancellationToken)" />
///     does not set <see cref="JobSubmitOptions.SubmittedBy" />. Register one implementation as a singleton, or use
///     <see cref="JobSubmitterIdentityRegistrationExtensions.AddJobSubmitterIdentity" /> for the claims-based one Flowly ships.
/// </summary>
/// <remarks>
///     <see cref="GetSubmittedBy" /> is called synchronously by <c>QueueJob</c> before its first <see langword="await" />, on
///     the caller's thread, so starting many <c>QueueJob</c> calls and awaiting them together with <c>Task.WhenAll</c> reads
///     the current user once per call on that thread. It is not safe to call <c>QueueJob</c> from parallel threads
///     (<c>Parallel.ForEachAsync</c>) when the implementation reads per-request state such as <c>HttpContext</c>.
/// </remarks>
public interface IJobSubmitterIdentityProvider
{
    /// <summary>
    ///     Returns who submits the job being queued, or <see langword="null" /> when no submitter is known (for example no
    ///     authenticated user). A value must not be empty or whitespace, must be at most
    ///     <see cref="JobSubmitOptions.SubmittedByMaxLength" /> characters and must not contain control characters; <c>QueueJob</c> throws
    ///     <see cref="InvalidOperationException" /> otherwise.
    /// </summary>
    /// <returns>The submitter, or <see langword="null" />.</returns>
    string? GetSubmittedBy();
}
