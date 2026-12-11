using Flowly.Jobs.Services;

namespace Flowly.Jobs;

/// <summary>
///     Service for tracking the status of jobs, including recurring jobs and one-time jobs. This service can be used to
///     query the current status of jobs, as well as to retrieve historical information about completed jobs.
/// </summary>
public interface IJobTrackingService
{
    /// <summary>
    ///     Gets a list of all recurring jobs, including their current status and next scheduled run time.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns>
    ///     A <see cref="Task" /> that represents the asynchronous operation, returning a collection of
    ///     <see cref="RecurringJobInfo" /> objects.
    /// </returns>
    Task<IReadOnlyCollection<RecurringJobInfo>> GetRecurringJobs(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Removes a recurring job from the job database, together with its saved state. Use it for a recurring job whose
    ///     handler has been deleted from the code: its row is otherwise kept, and with it the history of its last run.
    /// </summary>
    /// <remarks>
    ///     A host that still registers the handler creates the row again when it starts. Disable the handler instead
    ///     (<see cref="RecurringJobHandlerOptions.Enabled" />) to stop a job that is still in the code. The default
    ///     implementation of this member throws <see cref="NotSupportedException" />, so custom
    ///     <see cref="IJobTrackingService" /> implementations keep compiling.
    /// </remarks>
    /// <param name="jobId">The <see cref="RecurringJobInfo.JobId" /> of the recurring job.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns><see langword="true" /> when the recurring job was removed; <see langword="false" /> when no recurring job has that id.</returns>
    /// <exception cref="NotSupportedException">The implementation cannot remove recurring jobs.</exception>
    Task<bool> RemoveRecurringJob(Guid jobId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This job tracking service cannot remove recurring jobs.");

    /// <summary>
    ///     Gets a list of all one-time jobs, including their current status and scheduled run time.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns>
    ///     A <see cref="Task" /> that represents the asynchronous operation, returning a collection of
    ///     <see cref="JobInfo" /> objects.
    /// </returns>
    Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Retrieves one page of the one-time jobs matching <paramref name="jobQuery" />, newest first by
    ///     <see cref="JobInfo.Created" /> with the <see cref="JobInfo.JobIdentifier" /> as tie-breaker. Use
    ///     <see cref="JobQuery.ForUser" /> to show a user their own jobs and <see cref="JobQuery.All" /> for administrators.
    /// </summary>
    /// <remarks>
    ///     The built-in implementation filters, orders and pages in the database; a total count is only queried when
    ///     <see cref="JobQuery.IncludeTotalCount" /> is set. The default implementation of this member keeps custom
    ///     <see cref="IJobTrackingService" /> implementations working: it loads every job through
    ///     <see cref="GetJobs(CancellationToken)" /> and evaluates the query in memory. Flowly filters, it does not authorize:
    ///     the host application takes the user id from the signed-in user. Job rows are written asynchronously after
    ///     <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, JobSubmitOptions, CancellationToken)" /> returns.
    /// </remarks>
    /// <param name="jobQuery">Whose jobs, the filters, the page and whether the total count is wanted.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns>A <see cref="JobPage" /> with the jobs of the requested page and, when requested, the number of matching jobs.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="jobQuery" /> is <see langword="null" />.</exception>
    async Task<JobPage> QueryJobs(JobQuery jobQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobQuery);

        return JobQueryEvaluator.EvaluateJobs(await GetJobs(cancellationToken), jobQuery);
    }

    /// <summary>
    ///     Retrieves one page of job groups: the one-time jobs matching <paramref name="jobQuery" /> that have a
    ///     <see cref="JobSubmitOptions.CorrelationId" />, grouped by correlation id and job type, with the time the first job was
    ///     created and the number of jobs per state. Newest first by <see cref="JobGroupInfo.FirstCreated" />, with the correlation
    ///     id and job type name as tie-breakers. With <see cref="JobQuery.ForUser" /> it is the list of a user's batches.
    /// </summary>
    /// <remarks>
    ///     The user, correlation id and job type filters select the jobs that are grouped, so a group of
    ///     <see cref="JobQuery.ForUser" /> only counts that user's jobs. <see cref="JobQuery.States" /> selects the groups with
    ///     at least one job in one of those states, while the counts cover the whole group ("40 of 100 done"). The built-in
    ///     implementation groups, orders and pages in the database; the default implementation of this member evaluates the
    ///     query in memory over <see cref="GetJobs(CancellationToken)" />. The counts are a snapshot: rows appear asynchronously
    ///     after queueing, and a short <see cref="JobStateTrackingOptions.DeleteCompletedJobsAfter" /> shrinks the total of a group
    ///     that is still running.
    /// </remarks>
    /// <param name="jobQuery">Whose jobs, the filters, the page and whether the total count is wanted.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns>A <see cref="JobGroupPage" /> with the groups of the requested page and, when requested, the number of matching groups.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="jobQuery" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException"><see cref="JobQuery.WithoutCorrelationId" /> is set.</exception>
    async Task<JobGroupPage> QueryJobGroups(JobQuery jobQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobQuery);

        return JobQueryEvaluator.EvaluateGroups(await GetJobs(cancellationToken), jobQuery);
    }

    /// <summary>
    ///     Retrieves one page of the distinct submitters (<see cref="JobSubmitOptions.SubmittedBy" />) of one-time jobs, ordered by
    ///     value, optionally only those starting with <see cref="JobSubmitterQuery.Prefix" />.
    /// </summary>
    /// <remarks>
    ///     The result exposes every user who submitted a job and is meant for administrators only; Flowly does not authorize the
    ///     call. The built-in implementation runs in the database; the default implementation of this member evaluates the query
    ///     in memory over <see cref="GetJobs(CancellationToken)" /> with ordinal comparison.
    /// </remarks>
    /// <param name="jobSubmitterQuery">The prefix, the page and whether the total count is wanted.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns>A <see cref="JobSubmitterPage" /> with the submitters of the requested page and, when requested, the number of matches.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="jobSubmitterQuery" /> is <see langword="null" />.</exception>
    async Task<JobSubmitterPage> QuerySubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobSubmitterQuery);

        return JobQueryEvaluator.EvaluateSubmitters(await GetJobs(cancellationToken), jobSubmitterQuery);
    }

    /// <summary>
    ///     Retrieves one one-time job and the state its handler saved with
    ///     <see cref="IJobMessageContext{T}.SaveState{TState}(TState)" />, provided it matches <paramref name="scope" />.
    /// </summary>
    /// <remarks>
    ///     The scope keeps a user from opening someone else's job by its id: pass <see cref="JobQuery.ForUser" /> with the
    ///     signed-in user's id, or <see cref="JobQuery.All" /> for administrators. Every filter of the scope applies; its paging
    ///     is ignored. The default implementation of this member looks the job up through
    ///     <see cref="GetJobs(CancellationToken)" /> and returns no saved state.
    /// </remarks>
    /// <param name="jobIdentifier">The <see cref="JobInfo.JobIdentifier" /> of the job (<see cref="Model.JobId.InnerId" />).</param>
    /// <param name="scope">The jobs the caller may see.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
    /// <returns>
    ///     The <see cref="JobDetails" />, or <see langword="null" /> when no one-time job with that id exists within
    ///     <paramref name="scope" /> (also when it belongs to another user, so the caller cannot tell the two apart).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope" /> is <see langword="null" />.</exception>
    async Task<JobDetails?> GetJob(Guid jobIdentifier, JobQuery scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return JobQueryEvaluator.EvaluateJob(await GetJobs(cancellationToken), jobIdentifier, scope);
    }
}
