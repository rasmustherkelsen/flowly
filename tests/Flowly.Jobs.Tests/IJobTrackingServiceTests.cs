namespace Flowly.Jobs.Tests;

public class IJobTrackingServiceTests
{
    public class QueryJobs
    {
        [Fact]
        public async Task DefaultImplementation_FiltersOrdersAndPagesInMemory()
        {
            var newest = Job("user-1", "batch-1", BaseTime.AddMinutes(2));
            var middle = Job("user-1", "batch-1", BaseTime.AddMinutes(1));
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService(
                Job("user-1", "batch-1", BaseTime),
                middle,
                newest,
                Job("user-2", "batch-1", BaseTime.AddMinutes(3)));

            var page = await jobTrackingService.QueryJobs(JobQuery.ForUser("user-1") with { Take = 2, IncludeTotalCount = true });

            Assert.Equal([newest, middle], page.Items);
            Assert.Equal(3, page.TotalCount);
        }

        [Fact]
        public async Task DefaultImplementation_WithoutCorrelationId_ReturnsJobsWithoutOne()
        {
            var match = Job("user-1", null, BaseTime);
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService(match, Job("user-1", "batch-1", BaseTime));

            var page = await jobTrackingService.QueryJobs(JobQuery.All() with { WithoutCorrelationId = true });

            Assert.Equal(match, Assert.Single(page.Items));
        }
    }

    public class QueryJobGroups
    {
        [Fact]
        public async Task DefaultImplementation_SelectsGroupsByStateAndCountsWholeGroup()
        {
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService(
                Job("user-1", "batch-1", BaseTime.AddMinutes(1), JobState.Completed),
                Job("user-1", "batch-1", BaseTime, JobState.Failed),
                Job("user-1", "batch-2", BaseTime, JobState.Completed),
                Job("user-2", "batch-1", BaseTime, JobState.Failed),
                Job("user-1", null, BaseTime, JobState.Failed));

            var page = await jobTrackingService.QueryJobGroups(JobQuery.ForUser("user-1") with { States = [JobState.Failed], IncludeTotalCount = true });

            Assert.Equal(new JobGroupInfo("batch-1", "Job", BaseTime, 0, 0, 1, 1), Assert.Single(page.Items));
            Assert.Equal(1, page.TotalCount);
        }

        [Fact]
        public async Task DefaultImplementation_WithoutCorrelationId_Throws()
        {
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService();

            await Assert.ThrowsAsync<ArgumentException>(() => jobTrackingService.QueryJobGroups(JobQuery.All() with { WithoutCorrelationId = true }));
        }
    }

    public class QuerySubmitters
    {
        [Fact]
        public async Task DefaultImplementation_ReturnsDistinctSubmittersWithPrefixInOrder()
        {
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService(
                Job("bob", null, BaseTime),
                Job("alice", null, BaseTime),
                Job("albert", null, BaseTime),
                Job("alice", null, BaseTime),
                Job(null, null, BaseTime));

            var page = await jobTrackingService.QuerySubmitters(new JobSubmitterQuery { Prefix = "al", IncludeTotalCount = true });

            Assert.Equal(["albert", "alice"], page.Items);
            Assert.Equal(2, page.TotalCount);
        }
    }

    public class GetJob
    {
        [Fact]
        public async Task DefaultImplementation_ReturnsJobInScopeWithoutState()
        {
            var job = Job("user-1", null, BaseTime);
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService(job);

            var details = await jobTrackingService.GetJob(job.JobIdentifier, JobQuery.ForUser("user-1"));

            Assert.Equal(new JobDetails(job, null), details);
        }

        [Fact]
        public async Task DefaultImplementation_ForAnotherUsersJob_ReturnsNull()
        {
            var job = Job("user-2", null, BaseTime);
            IJobTrackingService jobTrackingService = new GetJobsOnlyJobTrackingService(job);

            Assert.Null(await jobTrackingService.GetJob(job.JobIdentifier, JobQuery.ForUser("user-1")));
        }
    }

    private static readonly DateTimeOffset BaseTime = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static JobInfo Job(string? submittedBy, string? correlationId, DateTimeOffset created, JobState state = JobState.Created)
        => new(Guid.NewGuid(), "Job", "desc", state, created, null, null, null, 0) { SubmittedBy = submittedBy, CorrelationId = correlationId };

    private sealed class GetJobsOnlyJobTrackingService(params JobInfo[] jobs) : IJobTrackingService
    {
        public Task<IReadOnlyCollection<RecurringJobInfo>> GetRecurringJobs(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<RecurringJobInfo>>([]);

        public Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<JobInfo>>(jobs);
    }
}
