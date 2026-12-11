using Flowly.Jobs.Repositories;

namespace Flowly.Jobs.Services;

internal class JobTrackingService(IJobStateRepository jobStateRepository, IJobQueryReader jobQueryReader) : IJobTrackingService
{
    public async Task<IReadOnlyCollection<RecurringJobInfo>> GetRecurringJobs(CancellationToken cancellationToken = default)
    {
        var jobs = await jobStateRepository.GetRecurringJobs();

        return jobs
            .Select(j => new RecurringJobInfo(j.JobId, j.JobTypeName, j.Description, j.CronExpression, j.Created, j.Started, j.Completed) { Enabled = j.Enabled })
            .ToList();
    }

    public Task<bool> RemoveRecurringJob(Guid jobId, CancellationToken cancellationToken = default)
        => jobStateRepository.RemoveRecurringJob(jobId, cancellationToken);

    public Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken = default)
        => jobQueryReader.GetJobs(cancellationToken);

    public Task<JobPage> QueryJobs(JobQuery jobQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobQuery);

        return jobQueryReader.QueryJobs(jobQuery, cancellationToken);
    }

    public Task<JobGroupPage> QueryJobGroups(JobQuery jobQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobQuery);

        return jobQueryReader.QueryJobGroups(jobQuery, cancellationToken);
    }

    public Task<JobSubmitterPage> QuerySubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobSubmitterQuery);

        return jobQueryReader.QuerySubmitters(jobSubmitterQuery, cancellationToken);
    }

    public Task<JobDetails?> GetJob(Guid jobIdentifier, JobQuery scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return jobQueryReader.GetJob(jobIdentifier, scope, cancellationToken);
    }
}
