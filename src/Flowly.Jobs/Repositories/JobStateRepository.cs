using System.Collections.Concurrent;
using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Senders;
using Flowly.Jobs.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Repositories;

internal class JobStateRepository(IDbContextFactory<JobStateDataContext> jobStateDataContextFactory, IJobFailureEvents jobFailureEvents) : IJobStateRepository
{
    internal const string HungJobFaultReason = "Hung job";

    internal const string StartDeadlineMissedFaultReason = "The job did not start before its start deadline";

    internal const string JobMessageNotSentFaultReason = "The job message could not be sent";

    internal const string RecurringRunOverranFaultReason = "The scheduled run exceeded its maximum run duration";

    internal const string RecurringRunMissedFaultReason = "The scheduled run did not start";

    internal static readonly TimeSpan StartDeadlineGracePeriod = TimeSpan.FromMinutes(5);

    private const int RemoveJobsBatchSize = 1000;

    private const int FailJobsBatchSize = 1000;

    private static readonly ConcurrentDictionary<string, long> JobTypeCache = new();

    private static readonly SemaphoreSlim ReadSemaphore = new(1, 1);

    public async Task CreateJobState(FlowlysysCreateJobStateMessage flowlysysCreateJobStateMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        if (await context.Jobs.AnyAsync(x => x.JobIdentifier == flowlysysCreateJobStateMessage.JobId.InnerId))
            return;

        var job = new Job
        {
            JobIdentifier = flowlysysCreateJobStateMessage.JobId.InnerId,
            Created = flowlysysCreateJobStateMessage.TimeStamp,
            JobTypeId = await GetOrCreateJobTypeId(context, flowlysysCreateJobStateMessage.JobTypeName),
            JobTypeName =  flowlysysCreateJobStateMessage.JobTypeName,
            Description = flowlysysCreateJobStateMessage.Description,
            StartBefore = flowlysysCreateJobStateMessage.StartBefore?.ToUniversalTime(),
            SubmittedBy = JobSubmitValues.NullIfInvalidSubmittedBy(flowlysysCreateJobStateMessage.SubmittedBy),
            CorrelationId = JobSubmitValues.NullIfInvalidCorrelationId(flowlysysCreateJobStateMessage.CorrelationId)
        };

        await context.Jobs.AddAsync(job);
        
        await context.SaveChangesAsync();
    }

    public async Task<JobId> CreateRecurringJobState(FlowlysysCreateRecurringJobStateMessage flowlysysCreateRecurringJobStateMessage, JobId jobId)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var existingJobIdentifier = await context.Jobs
            .Where(x => x.JobType!.Name == flowlysysCreateRecurringJobStateMessage.JobTypeName)
            .Select(x => (Guid?)x.JobIdentifier)
            .FirstOrDefaultAsync();

        var cronExpression = flowlysysCreateRecurringJobStateMessage.CronExpression;
        var maxRunDurationSeconds = flowlysysCreateRecurringJobStateMessage.MaxRunDurationSeconds;
        var startGracePeriodSeconds = flowlysysCreateRecurringJobStateMessage.StartGracePeriodSeconds;
        var enabled = flowlysysCreateRecurringJobStateMessage.Enabled;

        if (existingJobIdentifier.HasValue)
        {
            await context.Jobs
                .Where(x => x.JobType!.Name == flowlysysCreateRecurringJobStateMessage.JobTypeName)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(p => p.CronExpression, _ => cronExpression)
                    .SetProperty(p => p.Completed, _ => null)
                    .SetProperty(p => p.Started, _ => null)
                    .SetProperty(p => p.Triggered, _ => null)
                    .SetProperty(p => p.FirstTriggered, _ => null)
                    .SetProperty(p => p.MaxRunDurationSeconds, _ => maxRunDurationSeconds)
                    .SetProperty(p => p.StartGracePeriodSeconds, _ => startGracePeriodSeconds)
                    .SetProperty(p => p.Enabled, _ => enabled)
                    .SetProperty(p => p.CurrentState, _ => JobState.Created));

            return new JobId(existingJobIdentifier.Value);
        }

        var job = new Job
        {
            JobIdentifier = jobId.InnerId,
            Created = flowlysysCreateRecurringJobStateMessage.TimeStamp,
            JobTypeId = await GetOrCreateJobTypeId(context, flowlysysCreateRecurringJobStateMessage.JobTypeName),
            JobTypeName =  flowlysysCreateRecurringJobStateMessage.JobTypeName,
            Description = flowlysysCreateRecurringJobStateMessage.Description,
            IsRecurringJob = true,
            CronExpression = cronExpression,
            MaxRunDurationSeconds = maxRunDurationSeconds,
            StartGracePeriodSeconds = startGracePeriodSeconds,
            Enabled = enabled
        };

        await context.Jobs.AddAsync(job);

        await context.SaveChangesAsync();

        return jobId;
    }

    public Task UpdateJobState(FlowlysysUpdateJobStateMessage flowlysysUpdateJobStateMessage)
        => flowlysysUpdateJobStateMessage.JobState switch
        {
            JobState.Started => UpdateJobStarted(flowlysysUpdateJobStateMessage),
            JobState.Completed => UpdateJobCompleted(flowlysysUpdateJobStateMessage),
            _ => throw new InvalidOperationException($"Unsupported JobState: {flowlysysUpdateJobStateMessage.JobState}")
        };

    public async Task UpdateJobFailed(FlowlysysJobFailedMessage flowlysysJobFailedMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var faultReason = Truncate(flowlysysJobFailedMessage.FaultReason, Job.FaultReasonMaxLength);
        DateTimeOffset? completed = flowlysysJobFailedMessage.TimeStamp;
        var endedAttempt = flowlysysJobFailedMessage.EndedAttempt;

        var (existingJob, jobTypeName, isRecurringJob) = await GetExistingJobMetadata(context, flowlysysJobFailedMessage.JobId);
        var job = flowlysysJobFailedMessage.OnlyIfCreated
            ? existingJob.Where(x => x.IsRecurringJob == false && x.CurrentState == JobState.Created)
            : existingJob;

        var mayFail = ThatMayFail(job, endedAttempt, completed);

        var transitioned = await mayFail
            .Where(x => x.CurrentState != JobState.Failed)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Failed)
                .SetProperty(p => p.FaultReason, _ => faultReason)
                .SetProperty(p => p.Completed, _ => completed)
                .SetProperty(p => p.EndedAttempt, p => endedAttempt ?? p.EndedAttempt));

        if (transitioned == 0)
        {
            if (!flowlysysJobFailedMessage.OnlyIfCreated)
            {
                await mayFail
                    .Where(x => x.CurrentState == JobState.Failed)
                    .ExecuteUpdateAsync(x => x
                        .SetProperty(p => p.CurrentState, _ => JobState.Failed)
                        .SetProperty(p => p.FaultReason, _ => faultReason)
                        .SetProperty(p => p.Completed, _ => completed)
                        .SetProperty(p => p.EndedAttempt, p => endedAttempt ?? p.EndedAttempt));
            }

            return;
        }

        jobFailureEvents.FailureRecorded(
            flowlysysJobFailedMessage.JobId.InnerId,
            jobTypeName,
            flowlysysJobFailedMessage.FailureKind ?? JobFailureKinds.Unknown,
            isRecurringJob,
            endedAttempt);
    }

    public Task RemoveCompletedJobsOlderThan(TimeSpan age)
        => RemoveJobsOlderThan(JobState.Completed, age);

    public Task RemoveFailedJobsOlderThan(TimeSpan age)
        => RemoveJobsOlderThan(JobState.Failed, age);

    public async Task<IReadOnlyCollection<RecurringJob>> GetRecurringJobs()
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        return await context.Jobs
            .AsNoTracking()
            .Where(x => x.IsRecurringJob == true)
            .Select(j => new RecurringJob(j.JobIdentifier, j.JobType!.Name, j.Description, j.CronExpression!, j.Created, j.Started, j.Completed, j.Triggered, j.Enabled))
            .ToListAsync();
    }

    public async Task<bool> TryRecordTrigger(RecurringJob recurringJob, DateTimeOffset triggered)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var recorded = await context.Jobs
            .Where(x => x.JobIdentifier == recurringJob.JobId &&
                        x.IsRecurringJob &&
                        x.Started == recurringJob.Started &&
                        x.Completed == recurringJob.Completed &&
                        x.Triggered == recurringJob.Triggered)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.Triggered, _ => triggered)
                .SetProperty(p => p.FirstTriggered, p => p.FirstTriggered ?? triggered));

        return recorded == 1;
    }

    public async Task<bool> RemoveRecurringJob(Guid jobIdentifier, CancellationToken cancellationToken = default)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var removed = await context.Jobs
                .Where(x => x.JobIdentifier == jobIdentifier && x.IsRecurringJob)
                .ExecuteDeleteAsync(cancellationToken);

            if (removed == 0)
                return false;

            await RemoveRowsOfDeletedJobs(context, [jobIdentifier], cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return true;
        });
    }

    public async Task FailHungJobs(TimeSpan threshold)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        DateTimeOffset? now = DateTimeOffset.UtcNow;
        var cutoffTime = now.Value - threshold;

        var hungJobs = context.Jobs
            .Where(x => x.IsRecurringJob == false &&
                        x.CurrentState == JobState.Started &&
                        x.Started < cutoffTime &&
                        context.JobAliveStatuses.Any(y => y.JobIdentifier == x.JobIdentifier && y.LastAliveTimestamp >= cutoffTime) == false);

        await FailEach(hungJobs, now, HungJobFaultReason, JobFailureKinds.Hung);
    }

    public async Task FailJobsNotStartedBeforeDeadline()
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        DateTimeOffset? now = DateTimeOffset.UtcNow;
        var cutoffTime = now.Value - StartDeadlineGracePeriod;

        var lateJobs = context.Jobs
            .Where(x => x.IsRecurringJob == false &&
                        x.CurrentState == JobState.Created &&
                        x.StartBefore < cutoffTime);

        await FailEach(lateJobs, now, StartDeadlineMissedFaultReason, JobFailureKinds.StartDeadline);
    }

    public async Task FailOverranRecurringJobs(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        var runningJobs = await context.Jobs
            .AsNoTracking()
            .Where(x => x.IsRecurringJob && x.Enabled && x.CurrentState == JobState.Started && x.Started != null)
            .Select(x => new { x.JobIdentifier, x.JobTypeName, x.Started, x.MaxRunDurationSeconds })
            .ToListAsync(cancellationToken);

        DateTimeOffset? completed = now;

        foreach (var runningJob in runningJobs)
        {
            if (runningJob.Started is not { } started || now - started < RecurringJob.MaxRunDurationOrDefault(runningJob.MaxRunDurationSeconds))
                continue;

            var failed = await context.Jobs
                .Where(x => x.JobIdentifier == runningJob.JobIdentifier &&
                            x.Enabled &&
                            x.CurrentState == JobState.Started &&
                            x.Started == started)
                .ExecuteUpdateAsync(
                    x => x
                        .SetProperty(p => p.CurrentState, _ => JobState.Failed)
                        .SetProperty(p => p.FaultReason, _ => RecurringRunOverranFaultReason)
                        .SetProperty(p => p.Completed, _ => completed),
                    cancellationToken);

            if (failed > 0)
                jobFailureEvents.FailureRecorded(runningJob.JobIdentifier, runningJob.JobTypeName, JobFailureKinds.Hung, true, null);
        }
    }

    public async Task FailMissedRecurringJobs(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        var triggeredJobs = await context.Jobs
            .AsNoTracking()
            .Where(x => x.IsRecurringJob && x.Enabled && x.FirstTriggered != null)
            .Select(x => new { x.JobIdentifier, x.JobTypeName, x.FirstTriggered, x.StartGracePeriodSeconds })
            .ToListAsync(cancellationToken);

        DateTimeOffset? completed = now;

        foreach (var triggeredJob in triggeredJobs)
        {
            if (triggeredJob.FirstTriggered is not { } firstTriggered || now - firstTriggered < RecurringJob.StartGracePeriodOrDefault(triggeredJob.StartGracePeriodSeconds))
                continue;

            var failed = await context.Jobs
                .Where(x => x.JobIdentifier == triggeredJob.JobIdentifier &&
                            x.Enabled &&
                            x.FirstTriggered == firstTriggered)
                .ExecuteUpdateAsync(
                    x => x
                        .SetProperty(p => p.CurrentState, _ => JobState.Failed)
                        .SetProperty(p => p.FaultReason, _ => RecurringRunMissedFaultReason)
                        .SetProperty(p => p.Completed, _ => completed)
                        .SetProperty(p => p.Triggered, _ => null)
                        .SetProperty(p => p.FirstTriggered, _ => null),
                    cancellationToken);

            if (failed > 0)
                jobFailureEvents.FailureRecorded(triggeredJob.JobIdentifier, triggeredJob.JobTypeName, JobFailureKinds.Missed, true, null);
        }
    }

    private async Task FailEach(IQueryable<Job> jobs, DateTimeOffset? now, string faultReason, string failureKind)
    {
        while (true)
        {
            var candidates = await jobs
                .AsNoTracking()
                .Select(x => new { x.JobIdentifier, x.JobTypeName })
                .Take(FailJobsBatchSize)
                .ToListAsync();

            if (candidates.Count == 0)
                return;

            foreach (var candidate in candidates)
            {
                var failed = await jobs
                    .Where(x => x.JobIdentifier == candidate.JobIdentifier)
                    .ExecuteUpdateAsync(x => x
                        .SetProperty(p => p.Completed, _ => now)
                        .SetProperty(p => p.FaultReason, _ => faultReason)
                        .SetProperty(p => p.CurrentState, _ => JobState.Failed));

                if (failed > 0)
                    jobFailureEvents.FailureRecorded(candidate.JobIdentifier, candidate.JobTypeName, failureKind, false, null);
            }

            if (candidates.Count < FailJobsBatchSize)
                return;
        }
    }

    public async Task RemoveOrphanedJobAliveStatusesOlderThan(TimeSpan age)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var cutOffTime = DateTimeOffset.UtcNow - age;

        await context.JobAliveStatuses
            .Where(x => x.LastAliveTimestamp < cutOffTime && context.Jobs.Any(y => y.JobIdentifier == x.JobIdentifier) == false)
            .ExecuteDeleteAsync();
    }

    private async Task RemoveJobsOlderThan(JobState state, TimeSpan age)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var cutOffTime = DateTimeOffset.UtcNow - age;

        var expiredJobs = context.Jobs
            .Where(x => x.IsRecurringJob == false && x.CurrentState == state && x.Completed < cutOffTime);

        while (true)
        {
            var jobIdentifiers = await expiredJobs
                .Select(x => x.JobIdentifier)
                .Take(RemoveJobsBatchSize)
                .ToListAsync();

            if (jobIdentifiers.Count == 0)
                return;

            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync();

                await expiredJobs
                    .Where(x => jobIdentifiers.Contains(x.JobIdentifier))
                    .ExecuteDeleteAsync();

                await RemoveRowsOfDeletedJobs(context, jobIdentifiers);

                await transaction.CommitAsync();
            });

            if (jobIdentifiers.Count < RemoveJobsBatchSize)
                return;
        }
    }

    private static async Task RemoveRowsOfDeletedJobs(JobStateDataContext context, List<Guid> jobIdentifiers, CancellationToken cancellationToken = default)
    {
        await context.CustomJobStates
            .Where(x => jobIdentifiers.Contains(x.JobIdentifier) && context.Jobs.Any(y => y.JobIdentifier == x.JobIdentifier) == false)
            .ExecuteDeleteAsync(cancellationToken);

        await context.JobAliveStatuses
            .Where(x => jobIdentifiers.Contains(x.JobIdentifier) && context.Jobs.Any(y => y.JobIdentifier == x.JobIdentifier) == false)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private async Task UpdateJobStarted(FlowlysysUpdateJobStateMessage flowlysysUpdateJobStateMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        DateTimeOffset? started = flowlysysUpdateJobStateMessage.TimeStamp;
        var retryAttempt = flowlysysUpdateJobStateMessage.RetryAttempt;

        var job = await GetExistingJob(context, flowlysysUpdateJobStateMessage.JobId);

        var startedJobs = await ThatMayStart(job, retryAttempt, started)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Started)
                .SetProperty(p => p.Started, _ => started)
                .SetProperty(p => p.Triggered, _ => null)
                .SetProperty(p => p.FirstTriggered, _ => null)
                .SetProperty(p => p.Completed, _ => null)
                .SetProperty(p => p.FaultReason, p => p.FaultReason == HungJobFaultReason ||
                                                     p.FaultReason == StartDeadlineMissedFaultReason ||
                                                     p.FaultReason == RecurringRunOverranFaultReason ||
                                                     p.FaultReason == RecurringRunMissedFaultReason ||
                                                     p.FaultReason!.StartsWith(JobMessageNotSentFaultReason) ||
                                                     p.EndedAttempt != null
                    ? null
                    : p.FaultReason)
                .SetProperty(p => p.RetryAttempt, _ => retryAttempt));

        if (startedJobs == 0)
            await RecordLateStart(job, started, retryAttempt);
    }

    private static async Task RecordLateStart(IQueryable<Job> job, DateTimeOffset? started, int retryAttempt)
        => await job
            .Where(x => x.Started == null || x.RetryAttempt < retryAttempt)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.Started, _ => started)
                .SetProperty(p => p.RetryAttempt, _ => retryAttempt));

    private async Task UpdateJobCompleted(FlowlysysUpdateJobStateMessage flowlysysUpdateJobStateMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        DateTimeOffset? completed = flowlysysUpdateJobStateMessage.TimeStamp;
        var endedAttempt = flowlysysUpdateJobStateMessage.EndedAttempt;

        var (existingJob, jobTypeName, isRecurringJob) = await GetExistingJobMetadata(context, flowlysysUpdateJobStateMessage.JobId);
        var mayComplete = ThatMayComplete(existingJob, endedAttempt, completed);
        var hungFaultReason = isRecurringJob ? RecurringRunOverranFaultReason : HungJobFaultReason;

        var completedNormally = await mayComplete
            .Where(x => x.CurrentState != JobState.Failed || x.FaultReason != hungFaultReason)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Completed)
                .SetProperty(p => p.Completed, _ => completed)
                .SetProperty(p => p.FaultReason, _ => null)
                .SetProperty(p => p.EndedAttempt, p => endedAttempt ?? p.EndedAttempt));

        if (completedNormally > 0)
            return;

        var recovered = await mayComplete
            .Where(x => x.CurrentState == JobState.Failed && x.FaultReason == hungFaultReason)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Completed)
                .SetProperty(p => p.Completed, _ => completed)
                .SetProperty(p => p.FaultReason, _ => null)
                .SetProperty(p => p.EndedAttempt, p => endedAttempt ?? p.EndedAttempt));

        if (recovered > 0)
            jobFailureEvents.HungJobRecovered(flowlysysUpdateJobStateMessage.JobId.InnerId, jobTypeName, isRecurringJob);
    }

    private static IQueryable<Job> ThatMayStart(IQueryable<Job> job, int retryAttempt, DateTimeOffset? started)
        => job.Where(x => x.IsRecurringJob
            ? x.Completed == null || x.Completed <= started
            : x.RetryAttempt <= retryAttempt && (x.EndedAttempt == null || x.EndedAttempt < retryAttempt));

    private static IQueryable<Job> ThatMayComplete(IQueryable<Job> job, int? endedAttempt, DateTimeOffset? completed)
        => job.Where(x => x.IsRecurringJob
            ? x.Started == null || x.Started <= completed
            : endedAttempt == null || (x.RetryAttempt <= endedAttempt && (x.EndedAttempt == null || x.EndedAttempt <= endedAttempt)));

    private static IQueryable<Job> ThatMayFail(IQueryable<Job> job, int? endedAttempt, DateTimeOffset? completed)
        => ThatMayComplete(job, endedAttempt, completed).Where(x => endedAttempt == null || x.EndedAttempt != endedAttempt || x.CurrentState != JobState.Completed);

    private static async Task<IQueryable<Job>> GetExistingJob(JobStateDataContext context, JobId jobId)
    {
        var job = context.Jobs.Where(x => x.JobIdentifier == jobId.InnerId);

        if (await job.AnyAsync() == false)
            throw new InvalidOperationException("Unable to get job for state update");

        return job;
    }

    private static async Task<(IQueryable<Job> Job, string JobTypeName, bool IsRecurringJob)> GetExistingJobMetadata(JobStateDataContext context, JobId jobId)
    {
        var job = context.Jobs.Where(x => x.JobIdentifier == jobId.InnerId);

        var metadata = await job
            .AsNoTracking()
            .Select(x => new { x.JobTypeName, x.IsRecurringJob })
            .FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Unable to get job for state update");

        return (job, metadata.JobTypeName, metadata.IsRecurringJob);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (value is null || value.Length <= maxLength)
            return value;

        return value[..(char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength)];
    }

    private async Task<long> GetOrCreateJobTypeId(JobStateDataContext jobStateDataContext, string jobTypeName)
    {
        retry:

        if (JobTypeCache.TryGetValue(jobTypeName, out long id))
            return id;

        if (await ReadSemaphore.WaitAsync(TimeSpan.FromSeconds(1)) == false)
            goto retry;

        try
        {
            var jobTypeId = await FindJobTypeId(jobStateDataContext, jobTypeName) ?? await InsertJobType(jobStateDataContext, jobTypeName);

            JobTypeCache.TryAdd(jobTypeName, jobTypeId);

            return jobTypeId;
        }
        finally
        {
            ReadSemaphore.Release();
        }
    }

    private static async Task<long> InsertJobType(JobStateDataContext jobStateDataContext, string jobTypeName)
    {
        var jobTypeEntry = jobStateDataContext.JobTypes.Add(new JobType { Name = jobTypeName });

        try
        {
            await jobStateDataContext.SaveChangesAsync();

            return jobTypeEntry.Entity.Id;
        }
        catch (DbUpdateException)
        {
            jobTypeEntry.State = EntityState.Detached;

            if (await FindJobTypeId(jobStateDataContext, jobTypeName) is not { } concurrentlyCreatedJobTypeId)
                throw;

            return concurrentlyCreatedJobTypeId;
        }
    }

    private static Task<long?> FindJobTypeId(JobStateDataContext jobStateDataContext, string jobTypeName)
        => jobStateDataContext.JobTypes
            .AsNoTracking()
            .Where(x => x.Name == jobTypeName)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync();
}