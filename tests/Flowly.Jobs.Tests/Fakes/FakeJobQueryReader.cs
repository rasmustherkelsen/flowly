using Flowly.Jobs.Repositories;

namespace Flowly.Jobs.Tests.Fakes;

internal class FakeJobQueryReader : IJobQueryReader
{
    public IReadOnlyCollection<JobInfo> JobInfosToReturn { get; set; } = [];

    public JobPage JobPageToReturn { get; set; } = new([], null);

    public JobGroupPage JobGroupPageToReturn { get; set; } = new([], null);

    public JobSubmitterPage JobSubmitterPageToReturn { get; set; } = new([], null);

    public JobDetails? JobDetailsToReturn { get; set; }

    public List<object> QueriesExecuted { get; } = [];

    public Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken)
        => Task.FromResult(JobInfosToReturn);

    public Task<JobPage> QueryJobs(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        QueriesExecuted.Add(jobQuery);
        return Task.FromResult(JobPageToReturn);
    }

    public Task<JobGroupPage> QueryJobGroups(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        QueriesExecuted.Add(jobQuery);
        return Task.FromResult(JobGroupPageToReturn);
    }

    public Task<JobSubmitterPage> QuerySubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken)
    {
        QueriesExecuted.Add(jobSubmitterQuery);
        return Task.FromResult(JobSubmitterPageToReturn);
    }

    public Task<JobDetails?> GetJob(Guid jobIdentifier, JobQuery scope, CancellationToken cancellationToken)
    {
        QueriesExecuted.Add(scope);
        return Task.FromResult(JobDetailsToReturn);
    }
}
