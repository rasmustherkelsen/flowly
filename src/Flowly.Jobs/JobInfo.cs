namespace Flowly.Jobs;

/// <summary>
///     A snapshot of the current state of a one-time job instance, as returned by
///     <see cref="IJobTrackingService.GetJobs" />, <see cref="IJobTrackingService.QueryJobs" /> and
///     <see cref="IJobTrackingService.GetJob" />. The row is written asynchronously by job state tracking after
///     <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, JobSubmitOptions, CancellationToken)" /> returns, so a job just
///     queued can be missing for a moment.
/// </summary>
/// <param name="JobIdentifier">The unique identifier of the job instance.</param>
/// <param name="JobTypeName">The logical type name of the job, matching <see cref="IJobMessage.JobTypeName" />.</param>
/// <param name="Description">The human-readable description of the job instance from <see cref="IJobMessage.Description" />.</param>
/// <param name="CurrentState">
///     The current lifecycle state of the job. The state messages of a job can reach the tracker in any order; the
///     tracker orders them by attempt number, so this is the state of the latest attempt: a late or redelivered start
///     of an attempt whose completion or failure is already recorded does not return the job to
///     <see cref="JobState.Started" />, an end of an earlier attempt than <paramref name="RetryAttempt" /> is ignored,
///     and when the same attempt is reported both failed and completed, <see cref="JobState.Completed" /> wins. Updates
///     from job services of older Flowly versions carry no attempt and are applied in the order they arrive.
/// </param>
/// <param name="Created">The UTC time at which the job was first enqueued.</param>
/// <param name="Started">
///     The UTC time at which the attempt <paramref name="RetryAttempt" /> started (each retry replaces it), or
///     <see langword="null" /> if no start has been recorded yet. A job can be <see cref="JobState.Completed" /> or
///     <see cref="JobState.Failed" /> without a start time for a moment, when its end reached the tracker first.
/// </param>
/// <param name="Completed">
///     The UTC time at which the job reached a terminal state (<see cref="JobState.Completed" /> or
///     <see cref="JobState.Failed" />), or <see langword="null" /> if still in progress or started again.
/// </param>
/// <param name="FaultReason">
///     The exception message or error description of the recorded failure, cut to 1024 characters, or <c>Hung job</c>
///     when job state tracking marked the job <see cref="JobState.Failed" /> because it showed no sign of life for 30
///     minutes. It is cleared when the job completes. A newer alive signal or a new start clears <c>Hung job</c>, and the reason of a failure
///     reported for an earlier attempt. A reason reported without attempt number by a job service of an older Flowly
///     version stays on the <see cref="JobState.Started" /> job until it completes or fails again, unless an end with an
///     attempt number was recorded for the job before, as can happen during a rolling upgrade. Otherwise
///     <see langword="null" />.
/// </param>
/// <param name="RetryAttempt">
///     The retry attempt of the most recently recorded start, <c>0</c> for the initial execution. A start of an earlier
///     attempt that arrives late does not lower it.
/// </param>
public record JobInfo(
    Guid JobIdentifier,
    string JobTypeName,
    string Description,
    JobState CurrentState,
    DateTimeOffset Created,
    DateTimeOffset? Started,
    DateTimeOffset? Completed,
    string? FaultReason,
    int RetryAttempt)
{
    /// <summary>
    ///     Who submitted the job, as given by <see cref="JobSubmitOptions.SubmittedBy" /> or supplied by the registered
    ///     <see cref="IJobSubmitterIdentityProvider" />, or <see langword="null" /> when the job was queued without a submitter.
    /// </summary>
    public string? SubmittedBy { get; init; }

    /// <summary>
    ///     The group of jobs the job belongs to, as given by <see cref="JobSubmitOptions.CorrelationId" />, or
    ///     <see langword="null" /> when the job was queued without one.
    /// </summary>
    public string? CorrelationId { get; init; }
}
