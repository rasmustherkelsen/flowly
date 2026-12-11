using Flowly.Jobs.Model;
using Flowly.Jobs.Services;
using Flowly.Jobs.Tests.Fakes;

namespace Flowly.Jobs.Tests.Services;

public class JobTrackingServiceTests
{
    public class GetRecurringJobs
    {
        [Fact]
        public async Task ReturnsEmptyCollectionWhenRepositoryReturnsNone()
        {
            var jobStateRepository = new FakeJobStateRepository { RecurringJobsToReturn = [] };
            var jobTrackingService = new JobTrackingService(jobStateRepository, new FakeJobQueryReader());

            var result = await jobTrackingService.GetRecurringJobs();

            Assert.Empty(result);
        }

        [Fact]
        public async Task ProjectsRecurringJobFieldsIntoRecurringJobInfo()
        {
            var jobId = Guid.NewGuid();
            var created = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var started = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero);
            var completed = new DateTimeOffset(2025, 1, 3, 0, 0, 0, TimeSpan.Zero);
            var jobStateRepository = new FakeJobStateRepository
            {
                RecurringJobsToReturn =
                [
                    new RecurringJob(jobId, "JobTypeName", "description", "* * * * *", created, started, completed)
                ]
            };
            var jobTrackingService = new JobTrackingService(jobStateRepository, new FakeJobQueryReader());

            var result = await jobTrackingService.GetRecurringJobs();

            var info = Assert.Single(result);
            Assert.Equal(jobId, info.JobId);
            Assert.Equal("JobTypeName", info.JobTypeName);
            Assert.Equal("description", info.Description);
            Assert.Equal("* * * * *", info.CronExpression);
            Assert.Equal(created, info.Created);
            Assert.Equal(started, info.LastStarted);
            Assert.Equal(completed, info.LastCompleted);
            Assert.True(info.Enabled);
        }

        [Fact]
        public async Task MapsDisabledRecurringJobAsDisabled()
        {
            var jobId = Guid.NewGuid();
            var jobStateRepository = new FakeJobStateRepository
            {
                RecurringJobsToReturn =
                [
                    new RecurringJob(jobId, "DisabledJob", "description", "* * * * *", DateTimeOffset.UtcNow, null, null, enabled: false)
                ]
            };
            var jobTrackingService = new JobTrackingService(jobStateRepository, new FakeJobQueryReader());

            var result = await jobTrackingService.GetRecurringJobs();

            Assert.False(Assert.Single(result).Enabled);
        }
    }

    public class RemoveRecurringJob
    {
        [Fact]
        public async Task DelegatesToRepositoryAndReturnsItsResult()
        {
            var jobId = Guid.NewGuid();
            var jobStateRepository = new FakeJobStateRepository
            {
                RecurringJobsToReturn =
                [
                    new RecurringJob(jobId, "JobTypeName", "description", "* * * * *", DateTimeOffset.UtcNow, null, null)
                ]
            };
            var jobTrackingService = new JobTrackingService(jobStateRepository, new FakeJobQueryReader());

            var removed = await jobTrackingService.RemoveRecurringJob(jobId);

            Assert.True(removed);
            Assert.Equal(jobId, Assert.Single(jobStateRepository.RemovedRecurringJobs));
        }

        [Fact]
        public async Task ForAnUnknownJob_ReturnsFalse()
        {
            var jobStateRepository = new FakeJobStateRepository { RecurringJobsToReturn = [] };
            var jobTrackingService = new JobTrackingService(jobStateRepository, new FakeJobQueryReader());

            var removed = await jobTrackingService.RemoveRecurringJob(Guid.NewGuid());

            Assert.False(removed);
        }
    }

    public class GetJobs
    {
        [Fact]
        public async Task ReturnsReaderResult()
        {
            var infos = new List<JobInfo>
            {
                new(Guid.NewGuid(), "Job", "desc", JobState.Started, DateTimeOffset.UtcNow, null, null, null, 0)
            };
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), new FakeJobQueryReader { JobInfosToReturn = infos });

            var result = await jobTrackingService.GetJobs();

            Assert.Same(infos, result);
        }
    }

    public class QueryJobs
    {
        [Fact]
        public async Task PassesQueryToReaderAndReturnsItsPage()
        {
            var page = new JobPage([], 3);
            var jobQueryReader = new FakeJobQueryReader { JobPageToReturn = page };
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), jobQueryReader);
            var jobQuery = JobQuery.ForUser("user-1");

            var result = await jobTrackingService.QueryJobs(jobQuery);

            Assert.Same(page, result);
            Assert.Same(jobQuery, Assert.Single(jobQueryReader.QueriesExecuted));
        }

        [Fact]
        public async Task WithNullQuery_Throws()
        {
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), new FakeJobQueryReader());

            await Assert.ThrowsAsync<ArgumentNullException>(() => jobTrackingService.QueryJobs(null!));
        }
    }

    public class QueryJobGroups
    {
        [Fact]
        public async Task PassesQueryToReaderAndReturnsItsPage()
        {
            var page = new JobGroupPage([], 1);
            var jobQueryReader = new FakeJobQueryReader { JobGroupPageToReturn = page };
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), jobQueryReader);
            var jobQuery = JobQuery.All();

            var result = await jobTrackingService.QueryJobGroups(jobQuery);

            Assert.Same(page, result);
            Assert.Same(jobQuery, Assert.Single(jobQueryReader.QueriesExecuted));
        }
    }

    public class QuerySubmitters
    {
        [Fact]
        public async Task PassesQueryToReaderAndReturnsItsPage()
        {
            var page = new JobSubmitterPage(["user-1"], null);
            var jobQueryReader = new FakeJobQueryReader { JobSubmitterPageToReturn = page };
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), jobQueryReader);
            var jobSubmitterQuery = new JobSubmitterQuery { Prefix = "user" };

            var result = await jobTrackingService.QuerySubmitters(jobSubmitterQuery);

            Assert.Same(page, result);
            Assert.Same(jobSubmitterQuery, Assert.Single(jobQueryReader.QueriesExecuted));
        }
    }

    public class GetJob
    {
        [Fact]
        public async Task PassesScopeToReaderAndReturnsItsDetails()
        {
            var details = new JobDetails(new JobInfo(Guid.NewGuid(), "Job", "desc", JobState.Created, DateTimeOffset.UtcNow, null, null, null, 0), "{}");
            var jobQueryReader = new FakeJobQueryReader { JobDetailsToReturn = details };
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), jobQueryReader);
            var scope = JobQuery.ForUser("user-1");

            var result = await jobTrackingService.GetJob(details.Job.JobIdentifier, scope);

            Assert.Same(details, result);
            Assert.Same(scope, Assert.Single(jobQueryReader.QueriesExecuted));
        }

        [Fact]
        public async Task WithNullScope_Throws()
        {
            var jobTrackingService = new JobTrackingService(new FakeJobStateRepository(), new FakeJobQueryReader());

            await Assert.ThrowsAsync<ArgumentNullException>(() => jobTrackingService.GetJob(Guid.NewGuid(), null!));
        }
    }
}
