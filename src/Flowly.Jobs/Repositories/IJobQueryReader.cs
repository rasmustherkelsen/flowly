namespace Flowly.Jobs.Repositories;

internal interface IJobQueryReader
{
    Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken);

    Task<JobPage> QueryJobs(JobQuery jobQuery, CancellationToken cancellationToken);

    Task<JobGroupPage> QueryJobGroups(JobQuery jobQuery, CancellationToken cancellationToken);

    Task<JobSubmitterPage> QuerySubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken);

    Task<JobDetails?> GetJob(Guid jobIdentifier, JobQuery scope, CancellationToken cancellationToken);
}
