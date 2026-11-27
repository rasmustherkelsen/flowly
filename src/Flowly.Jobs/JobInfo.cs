namespace Flowly.Jobs;

/// <summary>
///     A snapshot of the current state of a one-time job instance, as returned by
///     <see cref="IJobTrackingService.GetJobs" />.
/// </summary>
/// <param name="JobIdentifier">The unique identifier of the job instance.</param>
/// <param name="JobTypeName">The logical type name of the job, matching <see cref="IJobMessage.JobTypeName" />.</param>
/// <param name="Description">The human-readable description of the job instance from <see cref="IJobMessage.Description" />.</param>
/// <param name="CurrentState">The current lifecycle state of the job.</param>
/// <param name="Created">The UTC time at which the job was first enqueued.</param>
/// <param name="Started">
///     The UTC time at which the most recently recorded attempt started (each retry replaces it), or <see langword="null" />
///     if not yet started.
/// </param>
/// <param name="Completed">
///     The UTC time at which the job reached a terminal state (<c>Completed</c> or <c>Failed</c>), or
///     <see langword="null" /> if still in progress or started again.
/// </param>
/// <param name="FaultReason">
///     The exception message or error description of the last recorded failure, or <c>Hung job</c> when job state
///     tracking marked the job <c>Failed</c> because it showed no sign of life for 30 minutes. It is cleared when the job
///     completes. A new start clears only <c>Hung job</c>; any other reason stays on the <c>Started</c> job until the job
///     completes or fails again. <see langword="null" /> if the job never failed, has completed, or started again after it
///     was marked as hung.
/// </param>
/// <param name="RetryAttempt">The retry attempt of the most recently recorded start, <c>0</c> for the initial execution.</param>
public record JobInfo(
    Guid JobIdentifier,
    string JobTypeName,
    string Description,
    JobState CurrentState,
    DateTimeOffset Created,
    DateTimeOffset? Started,
    DateTimeOffset? Completed,
    string? FaultReason,
    int RetryAttempt);