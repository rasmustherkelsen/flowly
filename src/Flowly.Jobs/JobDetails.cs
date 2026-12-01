namespace Flowly.Jobs;

/// <summary>
///     The result of <see cref="IJobTrackingService.GetJob" />: one job and the state its handler saved.
/// </summary>
/// <param name="Job">The job.</param>
/// <param name="CustomState">
///     The JSON of the state last saved by the handler with <see cref="IJobMessageContext{T}.SaveState{TState}(TState)" />, or
///     <see langword="null" /> when none has been saved (yet).
/// </param>
public sealed record JobDetails(JobInfo Job, string? CustomState);
