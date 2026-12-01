namespace Flowly.Jobs;

/// <summary>
///     A group of one-time jobs: the jobs queued with the same <see cref="JobSubmitOptions.CorrelationId" /> and the same job type,
///     restricted to the user of the <see cref="JobQuery" /> when it was created with <see cref="JobQuery.ForUser" />. The counts
///     cover all those jobs, whatever <see cref="JobQuery.States" /> selected.
/// </summary>
/// <remarks>
///     The counts are a snapshot: job rows appear asynchronously after <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, JobSubmitOptions, CancellationToken)" />
///     returns, so a group still being queued grows, and the retention of
///     <see cref="JobStateTrackingOptions.DeleteCompletedJobsAfter" /> removes completed jobs, so a short retention shrinks the total
///     of a group that is still running.
/// </remarks>
/// <param name="CorrelationId">The correlation id shared by the jobs of the group.</param>
/// <param name="JobTypeName">The job type shared by the jobs of the group, matching <see cref="IJobMessage.JobTypeName" />.</param>
/// <param name="FirstCreated">The <see cref="JobInfo.Created" /> time of the oldest job in the group.</param>
/// <param name="CreatedCount">The number of jobs in <see cref="JobState.Created" />.</param>
/// <param name="StartedCount">The number of jobs in <see cref="JobState.Started" />, including jobs waiting for a retry.</param>
/// <param name="CompletedCount">The number of jobs in <see cref="JobState.Completed" />.</param>
/// <param name="FailedCount">The number of jobs in <see cref="JobState.Failed" />.</param>
public sealed record JobGroupInfo(
    string CorrelationId,
    string JobTypeName,
    DateTimeOffset FirstCreated,
    int CreatedCount,
    int StartedCount,
    int CompletedCount,
    int FailedCount)
{
    /// <summary>
    ///     The number of jobs in the group: the sum of the four state counts.
    /// </summary>
    public int TotalCount => CreatedCount + StartedCount + CompletedCount + FailedCount;
}
