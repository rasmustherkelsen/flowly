using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Services;

namespace Flowly.Jobs.Repositories;

internal interface IJobStateRepository
{
    Task CreateJobState(FlowlysysCreateJobStateMessage flowlysysCreateJobStateMessage);

    Task<JobId> CreateRecurringJobState(FlowlysysCreateRecurringJobStateMessage flowlysysCreateRecurringJobStateMessage, JobId jobId);

    Task UpdateJobState(FlowlysysUpdateJobStateMessage flowlysysUpdateJobStateMessage);

    Task UpdateJobFailed(FlowlysysJobFailedMessage flowlysysJobFailedMessage);

    Task RemoveCompletedJobsOlderThan(TimeSpan age);

    Task RemoveFailedJobsOlderThan(TimeSpan age);

    Task RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan age);

    Task<IReadOnlyCollection<RecurringJob>> GetRecurringJobs();

    Task<bool> TryRecordTrigger(RecurringJob recurringJob, DateTimeOffset triggered);

    Task FailHungJobs(TimeSpan threshold);

    Task FailJobsNotStartedBeforeDeadline();

    Task FailOverranRecurringJobs(DateTimeOffset now, CancellationToken cancellationToken = default);

    Task FailMissedRecurringJobs(DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<bool> RemoveRecurringJob(Guid jobIdentifier, CancellationToken cancellationToken = default);
}
