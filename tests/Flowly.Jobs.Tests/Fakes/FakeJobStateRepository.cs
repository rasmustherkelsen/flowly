using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Services;

namespace Flowly.Jobs.Tests.Fakes;

internal class FakeJobStateRepository : IJobStateRepository
{
    public List<FlowlysysCreateJobStateMessage> CreatedJobStates { get; } = [];
    public List<(FlowlysysCreateRecurringJobStateMessage Message, JobId JobId)> CreatedRecurringJobStates { get; } = [];
    public List<FlowlysysUpdateJobStateMessage> UpdatedJobStates { get; } = [];
    public List<FlowlysysJobFailedMessage> FailedJobs { get; } = [];
    public List<TimeSpan> CompletedJobsRemovedOlderThan { get; } = [];
    public List<TimeSpan> FailedJobsRemovedOlderThan { get; } = [];
    public List<TimeSpan> HungJobThresholds { get; } = [];
    public List<TimeSpan> OrphanedJobAliveStatusesRemovedOlderThan { get; } = [];
    public int JobsNotStartedBeforeDeadlineFailedCount { get; private set; }
    public List<DateTimeOffset> OverranRecurringJobsFailedAt { get; } = [];
    public List<DateTimeOffset> MissedRecurringJobsFailedAt { get; } = [];
    public List<Guid> RemovedRecurringJobs { get; } = [];

    public IReadOnlyCollection<RecurringJob> RecurringJobsToReturn { get; set; } = [];
    public Action? OnGetRecurringJobsCalled { get; set; }

    public Task CreateJobState(FlowlysysCreateJobStateMessage flowlysysCreateJobStateMessage)
    {
        CreatedJobStates.Add(flowlysysCreateJobStateMessage);
        return Task.CompletedTask;
    }

    public JobId? StoredRecurringJobId { get; set; }

    public Task<JobId> CreateRecurringJobState(FlowlysysCreateRecurringJobStateMessage flowlysysCreateRecurringJobStateMessage, JobId jobId)
    {
        CreatedRecurringJobStates.Add((flowlysysCreateRecurringJobStateMessage, jobId));
        return Task.FromResult(StoredRecurringJobId ?? jobId);
    }

    public Task UpdateJobState(FlowlysysUpdateJobStateMessage flowlysysUpdateJobStateMessage)
    {
        UpdatedJobStates.Add(flowlysysUpdateJobStateMessage);
        return Task.CompletedTask;
    }

    public Task UpdateJobFailed(FlowlysysJobFailedMessage flowlysysJobFailedMessage)
    {
        FailedJobs.Add(flowlysysJobFailedMessage);
        return Task.CompletedTask;
    }

    public Task RemoveCompletedJobsOlderThan(TimeSpan age)
    {
        CompletedJobsRemovedOlderThan.Add(age);
        return Task.CompletedTask;
    }

    public Task RemoveFailedJobsOlderThan(TimeSpan age)
    {
        FailedJobsRemovedOlderThan.Add(age);
        return Task.CompletedTask;
    }

    public Task RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan age)
    {
        OrphanedJobAliveStatusesRemovedOlderThan.Add(age);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<RecurringJob>> GetRecurringJobs()
    {
        OnGetRecurringJobsCalled?.Invoke();
        return Task.FromResult(RecurringJobsToReturn);
    }

    public Action? OnTryRecordTriggerCalled { get; set; }

    public Task<bool> TryRecordTrigger(RecurringJob recurringJob, DateTimeOffset triggered)
    {
        OnTryRecordTriggerCalled?.Invoke();

        var stored = RecurringJobsToReturn.SingleOrDefault(x => x.JobId == recurringJob.JobId);
        if (stored == null || stored.Started != recurringJob.Started || stored.Completed != recurringJob.Completed || stored.Triggered != recurringJob.Triggered)
            return Task.FromResult(false);

        RecurringJobsToReturn = RecurringJobsToReturn
            .Select(x => x.JobId == stored.JobId
                ? new RecurringJob(x.JobId, x.JobTypeName, x.Description, x.CronExpression, x.Created, x.Started, x.Completed, triggered, x.Enabled)
                : x)
            .ToList();

        return Task.FromResult(true);
    }

    public Task FailHungJobs(TimeSpan threshold)
    {
        HungJobThresholds.Add(threshold);
        return Task.CompletedTask;
    }

    public Task FailJobsNotStartedBeforeDeadline()
    {
        JobsNotStartedBeforeDeadlineFailedCount++;
        return Task.CompletedTask;
    }

    public Task FailOverranRecurringJobs(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        OverranRecurringJobsFailedAt.Add(now);
        return Task.CompletedTask;
    }

    public Task FailMissedRecurringJobs(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        MissedRecurringJobsFailedAt.Add(now);
        return Task.CompletedTask;
    }

    public Task<bool> RemoveRecurringJob(Guid jobIdentifier, CancellationToken cancellationToken = default)
    {
        RemovedRecurringJobs.Add(jobIdentifier);
        return Task.FromResult(RecurringJobsToReturn.Any(x => x.JobId == jobIdentifier));
    }
}
