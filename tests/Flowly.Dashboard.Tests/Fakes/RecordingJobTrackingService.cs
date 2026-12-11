using Flowly.Jobs;

namespace Flowly.Dashboard.Tests.Fakes;

internal sealed class RecordingJobTrackingService : IJobTrackingService
{
    public List<JobQuery> JobQueries { get; } = [];

    public List<JobQuery> JobGroupQueries { get; } = [];

    public List<JobSubmitterQuery> SubmitterQueries { get; } = [];

    public int GetJobsCalls { get; private set; }

    public List<Guid> RemovedRecurringJobs { get; } = [];

    public bool RecurringJobExists { get; set; } = true;

    public JobPage JobPageToReturn { get; set; } = new([], null);

    public JobGroupPage JobGroupPageToReturn { get; set; } = new([], null);

    public JobSubmitterPage SubmitterPageToReturn { get; set; } = new([], null);

    public Task<IReadOnlyCollection<RecurringJobInfo>> GetRecurringJobs(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyCollection<RecurringJobInfo>>([]);

    public Task<bool> RemoveRecurringJob(Guid jobId, CancellationToken cancellationToken = default)
    {
        RemovedRecurringJobs.Add(jobId);

        return Task.FromResult(RecurringJobExists);
    }

    public Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken = default)
    {
        GetJobsCalls++;

        return Task.FromResult<IReadOnlyCollection<JobInfo>>(JobPageToReturn.Items);
    }

    public Task<JobPage> QueryJobs(JobQuery jobQuery, CancellationToken cancellationToken = default)
    {
        JobQueries.Add(jobQuery);

        return Task.FromResult(JobPageToReturn);
    }

    public Task<JobGroupPage> QueryJobGroups(JobQuery jobQuery, CancellationToken cancellationToken = default)
    {
        JobGroupQueries.Add(jobQuery);

        return Task.FromResult(JobGroupPageToReturn);
    }

    public Task<JobSubmitterPage> QuerySubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken = default)
    {
        SubmitterQueries.Add(jobSubmitterQuery);

        return Task.FromResult(SubmitterPageToReturn);
    }
}
