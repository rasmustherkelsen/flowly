using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Tests.Helpers;

namespace Flowly.Jobs.Tests.Repositories;

public class JobQueryReaderTests
{
    public class GetJobs
    {
        [Fact]
        public async Task ReturnsOneTimeJobsWithSubmitterAndCorrelationId()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "user-1", correlationId: "batch-1");
            await Seed(factory, isRecurring: true);

            var job = Assert.Single(await jobQueryReader.GetJobs(CancellationToken.None));

            Assert.Equal("user-1", job.SubmittedBy);
            Assert.Equal("batch-1", job.CorrelationId);
        }
    }

    public class QueryJobs
    {
        [Fact]
        public async Task ForUser_ReturnsOnlyThatUsersJobsNewestFirst()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var older = await Seed(factory, submittedBy: "user-1", created: BaseTime);
            var newer = await Seed(factory, submittedBy: "user-1", created: BaseTime.AddMinutes(1));
            await Seed(factory, submittedBy: "user-2", created: BaseTime.AddMinutes(2));
            await Seed(factory, created: BaseTime.AddMinutes(3));

            var page = await jobQueryReader.QueryJobs(JobQuery.ForUser("user-1"), CancellationToken.None);

            Assert.Equal([newer, older], page.Items.Select(j => j.JobIdentifier));
            Assert.Null(page.TotalCount);
        }

        [Fact]
        public async Task All_ReturnsEveryOneTimeJob()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "user-1");
            await Seed(factory);
            await Seed(factory, isRecurring: true);

            var page = await jobQueryReader.QueryJobs(JobQuery.All() with { IncludeTotalCount = true }, CancellationToken.None);

            Assert.Equal(2, page.Items.Count);
            Assert.Equal(2, page.TotalCount);
        }

        [Fact]
        public async Task FiltersByCorrelationIdJobTypeAndStates()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var match = await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Failed);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Created);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "B", state: JobState.Failed);
            await Seed(factory, correlationId: "batch-2", jobTypeName: "A", state: JobState.Failed);

            var page = await jobQueryReader.QueryJobs(
                JobQuery.All() with { CorrelationId = "batch-1", JobTypeName = "A", States = [JobState.Failed, JobState.Completed] },
                CancellationToken.None);

            Assert.Equal(match, Assert.Single(page.Items).JobIdentifier);
        }

        [Fact]
        public async Task WithoutCorrelationId_ReturnsOnlyJobsWithoutOne()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var match = await Seed(factory);
            await Seed(factory, correlationId: "batch-1");

            var page = await jobQueryReader.QueryJobs(JobQuery.All() with { WithoutCorrelationId = true }, CancellationToken.None);

            Assert.Equal(match, Assert.Single(page.Items).JobIdentifier);
        }

        [Fact]
        public async Task WithEmptyStates_DoesNotFilterOnState()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, state: JobState.Created);
            await Seed(factory, state: JobState.Completed);

            var page = await jobQueryReader.QueryJobs(JobQuery.All() with { States = [] }, CancellationToken.None);

            Assert.Equal(2, page.Items.Count);
        }

        [Fact]
        public async Task PagesAndCountsIndependentlyOfPage()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, created: BaseTime);
            var second = await Seed(factory, created: BaseTime.AddMinutes(1));
            await Seed(factory, created: BaseTime.AddMinutes(2));

            var page = await jobQueryReader.QueryJobs(JobQuery.All() with { Skip = 1, Take = 1, IncludeTotalCount = true }, CancellationToken.None);

            Assert.Equal(second, Assert.Single(page.Items).JobIdentifier);
            Assert.Equal(3, page.TotalCount);
        }

        [Fact]
        public async Task WithSameCreatedTime_OrdersByJobIdentifier()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var first = await Seed(factory);
            var second = await Seed(factory);

            var page = await jobQueryReader.QueryJobs(JobQuery.All(), CancellationToken.None);

            Assert.Equal(new[] { first, second }.Order(), page.Items.Select(j => j.JobIdentifier));
        }

        [Fact]
        public async Task WithoutTake_ReturnsAtMostDefaultTake()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            for (var i = 0; i < JobQuery.DefaultTake + 1; i++)
            {
                await Seed(factory);
            }

            var page = await jobQueryReader.QueryJobs(JobQuery.All(), CancellationToken.None);

            Assert.Equal(JobQuery.DefaultTake, page.Items.Count);
        }
    }

    public class QueryJobGroups
    {
        [Fact]
        public async Task GroupsByCorrelationIdAndJobTypeWithCountsPerState()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Completed, created: BaseTime.AddMinutes(1));
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Completed, created: BaseTime);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Started, created: BaseTime.AddMinutes(2));
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Failed, created: BaseTime.AddMinutes(3));
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Created, created: BaseTime.AddMinutes(4));
            await Seed(factory, correlationId: "batch-1", jobTypeName: "B", created: BaseTime.AddMinutes(5));
            await Seed(factory, jobTypeName: "A", created: BaseTime.AddMinutes(6));

            var page = await jobQueryReader.QueryJobGroups(JobQuery.All() with { IncludeTotalCount = true }, CancellationToken.None);

            Assert.Equal(2, page.TotalCount);
            Assert.Equal(["B", "A"], page.Items.Select(g => g.JobTypeName));
            Assert.Equal(new JobGroupInfo("batch-1", "A", BaseTime, 1, 1, 2, 1), page.Items[1]);
        }

        [Fact]
        public async Task ForUser_CountsOnlyThatUsersJobs()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "user-1", correlationId: "batch-1", jobTypeName: "A");
            await Seed(factory, submittedBy: "user-2", correlationId: "batch-1", jobTypeName: "A");
            await Seed(factory, submittedBy: "user-2", correlationId: "batch-2", jobTypeName: "A");

            var page = await jobQueryReader.QueryJobGroups(JobQuery.ForUser("user-1"), CancellationToken.None);

            var group = Assert.Single(page.Items);
            Assert.Equal("batch-1", group.CorrelationId);
            Assert.Equal(1, group.TotalCount);
        }

        [Fact]
        public async Task WithStates_SelectsGroupsWithAMatchingJobAndCountsTheWholeGroup()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Completed);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A", state: JobState.Started);
            await Seed(factory, correlationId: "batch-2", jobTypeName: "A", state: JobState.Completed);

            var page = await jobQueryReader.QueryJobGroups(JobQuery.All() with { States = [JobState.Started], IncludeTotalCount = true }, CancellationToken.None);

            var group = Assert.Single(page.Items);
            Assert.Equal("batch-1", group.CorrelationId);
            Assert.Equal(2, group.TotalCount);
            Assert.Equal(1, page.TotalCount);
        }

        [Fact]
        public async Task ForUser_WithStatesMatchingOnlyAnotherUsersJob_ReturnsNoGroup()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "user-1", correlationId: "batch-1", state: JobState.Completed);
            await Seed(factory, submittedBy: "user-2", correlationId: "batch-1", state: JobState.Failed);

            var page = await jobQueryReader.QueryJobGroups(JobQuery.ForUser("user-1") with { States = [JobState.Failed], IncludeTotalCount = true }, CancellationToken.None);

            Assert.Empty(page.Items);
            Assert.Equal(0, page.TotalCount);
        }

        [Fact]
        public async Task FiltersByCorrelationIdAndJobType()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, correlationId: "batch-1", jobTypeName: "A");
            await Seed(factory, correlationId: "batch-1", jobTypeName: "B");
            await Seed(factory, correlationId: "batch-2", jobTypeName: "A");

            var page = await jobQueryReader.QueryJobGroups(JobQuery.All() with { CorrelationId = "batch-1", JobTypeName = "A" }, CancellationToken.None);

            var group = Assert.Single(page.Items);
            Assert.Equal(("batch-1", "A"), (group.CorrelationId, group.JobTypeName));
        }

        [Fact]
        public async Task Pages()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, correlationId: "batch-1", created: BaseTime);
            await Seed(factory, correlationId: "batch-2", created: BaseTime.AddMinutes(1));
            await Seed(factory, correlationId: "batch-3", created: BaseTime.AddMinutes(2));

            var page = await jobQueryReader.QueryJobGroups(JobQuery.All() with { Skip = 1, Take = 1 }, CancellationToken.None);

            Assert.Equal("batch-2", Assert.Single(page.Items).CorrelationId);
        }

        [Fact]
        public async Task WithoutCorrelationId_Throws()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);

            await Assert.ThrowsAsync<ArgumentException>(() => jobQueryReader.QueryJobGroups(JobQuery.All() with { WithoutCorrelationId = true }, CancellationToken.None));
        }
    }

    public class QuerySubmitters
    {
        [Fact]
        public async Task ReturnsDistinctSubmittersInOrder()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "bob");
            await Seed(factory, submittedBy: "alice");
            await Seed(factory, submittedBy: "bob");
            await Seed(factory);

            var page = await jobQueryReader.QuerySubmitters(new JobSubmitterQuery { IncludeTotalCount = true }, CancellationToken.None);

            Assert.Equal(["alice", "bob"], page.Items);
            Assert.Equal(2, page.TotalCount);
        }

        [Fact]
        public async Task WithPrefix_ReturnsOnlyMatchingSubmitters()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "alice");
            await Seed(factory, submittedBy: "albert");
            await Seed(factory, submittedBy: "bob");
            await Seed(factory, submittedBy: "a%b");

            var page = await jobQueryReader.QuerySubmitters(new JobSubmitterQuery { Prefix = "al" }, CancellationToken.None);

            Assert.Equal(["albert", "alice"], page.Items);
        }

        [Fact]
        public async Task WithWildcardInPrefix_MatchesItLiterally()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "a%b");
            await Seed(factory, submittedBy: "axb");

            var page = await jobQueryReader.QuerySubmitters(new JobSubmitterQuery { Prefix = "a%" }, CancellationToken.None);

            Assert.Equal(["a%b"], page.Items);
        }

        [Fact]
        public async Task Pages()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            await Seed(factory, submittedBy: "a");
            await Seed(factory, submittedBy: "b");
            await Seed(factory, submittedBy: "c");

            var page = await jobQueryReader.QuerySubmitters(new JobSubmitterQuery { Skip = 1, Take = 1 }, CancellationToken.None);

            Assert.Equal(["b"], page.Items);
        }
    }

    public class GetJob
    {
        [Fact]
        public async Task ReturnsJobWithCustomState()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var jobIdentifier = await Seed(factory, submittedBy: "user-1");
            await SeedCustomState(factory, jobIdentifier, "{\"Step\":2}");

            var details = await jobQueryReader.GetJob(jobIdentifier, JobQuery.ForUser("user-1"), CancellationToken.None);

            Assert.NotNull(details);
            Assert.Equal(jobIdentifier, details.Job.JobIdentifier);
            Assert.Equal("{\"Step\":2}", details.CustomState);
        }

        [Fact]
        public async Task WithoutCustomState_ReturnsNullState()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var jobIdentifier = await Seed(factory);

            var details = await jobQueryReader.GetJob(jobIdentifier, JobQuery.All(), CancellationToken.None);

            Assert.NotNull(details);
            Assert.Null(details.CustomState);
        }

        [Fact]
        public async Task ForAnotherUsersJob_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var jobIdentifier = await Seed(factory, submittedBy: "user-2");

            Assert.Null(await jobQueryReader.GetJob(jobIdentifier, JobQuery.ForUser("user-1"), CancellationToken.None));
        }

        [Fact]
        public async Task WithScopeFilterNotMatchingTheJob_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var jobIdentifier = await Seed(factory, submittedBy: "user-1", correlationId: "batch-1", state: JobState.Completed);

            Assert.Null(await jobQueryReader.GetJob(jobIdentifier, JobQuery.ForUser("user-1") with { CorrelationId = "batch-2" }, CancellationToken.None));
            Assert.Null(await jobQueryReader.GetJob(jobIdentifier, JobQuery.ForUser("user-1") with { States = [JobState.Failed] }, CancellationToken.None));
        }

        [Fact]
        public async Task ForRecurringJob_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var jobQueryReader = new JobQueryReader(factory);
            var jobIdentifier = await Seed(factory, isRecurring: true);

            Assert.Null(await jobQueryReader.GetJob(jobIdentifier, JobQuery.All(), CancellationToken.None));
        }
    }

    private static readonly DateTimeOffset BaseTime = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task<Guid> Seed(
        SqliteDbContextFactory factory,
        string? submittedBy = null,
        string? correlationId = null,
        string jobTypeName = "Job",
        JobState state = JobState.Created,
        DateTimeOffset? created = null,
        bool isRecurring = false)
    {
        await using var context = await factory.CreateDbContextAsync();

        var jobType = context.JobTypes.FirstOrDefault(t => t.Name == jobTypeName);
        if (jobType is null)
        {
            jobType = new JobType { Name = jobTypeName };
            context.JobTypes.Add(jobType);
            await context.SaveChangesAsync();
        }

        var job = new Job
        {
            JobIdentifier = Guid.NewGuid(),
            JobTypeId = jobType.Id,
            JobTypeName = jobTypeName,
            Description = "Seeded job",
            Created = created ?? BaseTime,
            CurrentState = state,
            IsRecurringJob = isRecurring,
            SubmittedBy = submittedBy,
            CorrelationId = correlationId
        };

        context.Jobs.Add(job);
        await context.SaveChangesAsync();

        return job.JobIdentifier;
    }

    private static async Task SeedCustomState(SqliteDbContextFactory factory, Guid jobIdentifier, string customState)
    {
        await using var context = await factory.CreateDbContextAsync();
        context.CustomJobStates.Add(new CustomJobState { JobIdentifier = jobIdentifier, CustomState = customState });
        await context.SaveChangesAsync();
    }
}
