using System.Collections.Concurrent;
using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Senders;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Repositories;

internal class JobStateRepository(IDbContextFactory<JobStateDataContext> jobStateDataContextFactory) : IJobStateRepository
{
    internal const string HungJobFaultReason = "Hung job";

    internal const string StartDeadlineMissedFaultReason = "The job did not start before its start deadline";

    internal const string JobMessageNotSentFaultReason = "The job message could not be sent";

    internal static readonly TimeSpan StartDeadlineGracePeriod = TimeSpan.FromMinutes(5);

    private const int RemoveJobsBatchSize = 1000;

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

        if (existingJobIdentifier.HasValue)
        {
            var cronExpression = flowlysysCreateRecurringJobStateMessage.CronExpression;

            await context.Jobs
                .Where(x => x.JobType!.Name == flowlysysCreateRecurringJobStateMessage.JobTypeName)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(p => p.CronExpression, _ => cronExpression)
                    .SetProperty(p => p.Completed, _ => null)
                    .SetProperty(p => p.Started, _ => null)
                    .SetProperty(p => p.Triggered, _ => null)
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
            CronExpression = flowlysysCreateRecurringJobStateMessage.CronExpression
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

        var job = await GetExistingJob(context, flowlysysJobFailedMessage.JobId);

        if (flowlysysJobFailedMessage.OnlyIfCreated)
            job = job.Where(x => x.IsRecurringJob == false && x.CurrentState == JobState.Created);

        await ThatMayFail(job, endedAttempt, completed)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Failed)
                .SetProperty(p => p.FaultReason, _ => faultReason)
                .SetProperty(p => p.Completed, _ => completed)
                .SetProperty(p => p.EndedAttempt, p => endedAttempt ?? p.EndedAttempt));
    }

    public Task RemoveCompletedJobsOlderThan(TimeSpan age)
        => RemoveJobsOlderThan(JobState.Completed, age);

    public Task RemoveFailedJobsOlderThan(TimeSpan age)
        => RemoveJobsOlderThan(JobState.Failed, age);

    public async Task<IReadOnlyCollection<JobInfo>> Query(JobQuery query)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var q = context.Jobs.AsNoTracking().Where(x => x.IsRecurringJob == false);

        if (query.JobId.HasValue)
            q = q.Where(x => x.JobIdentifier == query.JobId.Value);

        if (query.JobType is not null)
            q = q.Where(x => x.JobTypeName == query.JobType);

        return await q
            .Select(j => new JobInfo(
                j.JobIdentifier,
                j.JobTypeName,
                j.Description,
                j.CurrentState,
                j.Created,
                j.Started,
                j.Completed,
                j.FaultReason,
                j.RetryAttempt))
            .ToListAsync();
    }

    public async Task<IReadOnlyCollection<RecurringJob>> GetRecurringJobs()
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        return await context.Jobs
            .AsNoTracking()
            .Where(x => x.IsRecurringJob == true)
            .Select(j => new RecurringJob(j.JobIdentifier, j.JobType!.Name, j.Description, j.CronExpression!, j.Created, j.Started, j.Completed, j.Triggered))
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
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.Triggered, _ => triggered));

        return recorded == 1;
    }

    public async Task FailHungJobs(TimeSpan threshold)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        DateTimeOffset? now = DateTimeOffset.UtcNow;
        var cutoffTime = now.Value - threshold;

        await context.Jobs
            .Where(x => x.IsRecurringJob == false &&
                        x.CurrentState == JobState.Started &&
                        x.Started < cutoffTime &&
                        context.JobAliveStatuses.Any(y => y.JobIdentifier == x.JobIdentifier && y.LastAliveTimestamp >= cutoffTime) == false)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.Completed, _ => now)
                .SetProperty(p => p.FaultReason, _ => HungJobFaultReason)
                .SetProperty(p => p.CurrentState, _ => JobState.Failed));
    }

    public async Task FailJobsNotStartedBeforeDeadline()
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        DateTimeOffset? now = DateTimeOffset.UtcNow;
        var cutoffTime = now.Value - StartDeadlineGracePeriod;

        await context.Jobs
            .Where(x => x.IsRecurringJob == false &&
                        x.CurrentState == JobState.Created &&
                        x.StartBefore < cutoffTime)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.Completed, _ => now)
                .SetProperty(p => p.FaultReason, _ => StartDeadlineMissedFaultReason)
                .SetProperty(p => p.CurrentState, _ => JobState.Failed));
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

    private static async Task RemoveRowsOfDeletedJobs(JobStateDataContext context, List<Guid> jobIdentifiers)
    {
        await context.CustomJobStates
            .Where(x => jobIdentifiers.Contains(x.JobIdentifier) && context.Jobs.Any(y => y.JobIdentifier == x.JobIdentifier) == false)
            .ExecuteDeleteAsync();

        await context.JobAliveStatuses
            .Where(x => jobIdentifiers.Contains(x.JobIdentifier) && context.Jobs.Any(y => y.JobIdentifier == x.JobIdentifier) == false)
            .ExecuteDeleteAsync();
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
                .SetProperty(p => p.Completed, _ => null)
                .SetProperty(p => p.FaultReason, p => p.FaultReason == HungJobFaultReason ||
                                                     p.FaultReason == StartDeadlineMissedFaultReason ||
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

        var job = await GetExistingJob(context, flowlysysUpdateJobStateMessage.JobId);

        await ThatMayComplete(job, endedAttempt, completed)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Completed)
                .SetProperty(p => p.Completed, _ => completed)
                .SetProperty(p => p.FaultReason, _ => null)
                .SetProperty(p => p.EndedAttempt, p => endedAttempt ?? p.EndedAttempt));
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