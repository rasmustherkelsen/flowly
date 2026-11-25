using System.Collections.Concurrent;
using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Repositories;

internal class JobStateRepository(IDbContextFactory<JobStateDataContext> jobStateDataContextFactory) : IJobStateRepository
{
    private static readonly ConcurrentDictionary<string, long> JobTypeCache = new();

    private static readonly SemaphoreSlim ReadSemaphore = new(1, 1);

    public async Task CreateJobState(FlowlysysCreateJobStateMessage flowlysysCreateJobStateMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var job = new Job
        {
            JobIdentifier = flowlysysCreateJobStateMessage.JobId.InnerId,
            Created = flowlysysCreateJobStateMessage.TimeStamp,
            JobTypeId = await GetOrCreateJobTypeId(context, flowlysysCreateJobStateMessage.JobTypeName),
            JobTypeName =  flowlysysCreateJobStateMessage.JobTypeName,
            Description = flowlysysCreateJobStateMessage.Description
        };

        await context.Jobs.AddAsync(job);
        
        await context.SaveChangesAsync();
    }

    public async Task CreateRecurringJobState(FlowlysysCreateRecurringJobStateMessage flowlysysCreateRecurringJobStateMessage, JobId jobId)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        if (await context.Jobs.AnyAsync(x => x.JobType!.Name == flowlysysCreateRecurringJobStateMessage.JobTypeName))
        {
            var cronExpression = flowlysysCreateRecurringJobStateMessage.CronExpression;

            await context.Jobs
                .Where(x => x.JobType!.Name == flowlysysCreateRecurringJobStateMessage.JobTypeName)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(p => p.CronExpression, _ => cronExpression)
                    .SetProperty(p => p.Completed, _ => null)
                    .SetProperty(p => p.Started, _ => null)
                    .SetProperty(p => p.CurrentState, _ => JobState.Created));

            return;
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
    }

    public async Task UpdateJobState(FlowlysysUpdateJobStateMessage flowlysysUpdateJobStateMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var job = await ResilientGetJob(context, flowlysysUpdateJobStateMessage.JobId);

        job.CurrentState = flowlysysUpdateJobStateMessage.JobState;

        switch (flowlysysUpdateJobStateMessage.JobState)
        {
            case JobState.Started:
                if (StartedAfterLastFailure(job, flowlysysUpdateJobStateMessage.TimeStamp))
                    job.FaultReason = null;

                job.Started = flowlysysUpdateJobStateMessage.TimeStamp;
                job.Completed = null;
                job.RetryAttempt = flowlysysUpdateJobStateMessage.RetryAttempt;
                break;

            case JobState.Completed:
                job.Completed = flowlysysUpdateJobStateMessage.TimeStamp;
                job.FaultReason = null;
                break;

            default:
                throw new InvalidOperationException($"Unsupported JobState: {flowlysysUpdateJobStateMessage.JobState}");
        }

        await context.SaveChangesAsync();
    }

    public async Task UpdateJobFailed(FlowlysysJobFailedMessage flowlysysJobFailedMessage)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var faultReason = flowlysysJobFailedMessage.FaultReason;
        DateTimeOffset? completedAt = flowlysysJobFailedMessage.TimeStamp;

        await context.Jobs
            .Where(x => x.JobIdentifier == flowlysysJobFailedMessage.JobId.InnerId)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Failed)
                .SetProperty(p => p.FaultReason, _ => faultReason)
                .SetProperty(p => p.Completed, _ => completedAt));
    }

    public async Task RemoveCompletedJobsOlderThan(TimeSpan age)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var cutOffTime = DateTimeOffset.UtcNow - age;

        await context.Jobs
            .Where(x => x.IsRecurringJob == false && x.CurrentState == JobState.Completed && x.Completed < cutOffTime)
            .ExecuteDeleteAsync();
    }

    public async Task RemoveFailedJobsOlderThan(TimeSpan age)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        var cutOffTime = DateTimeOffset.UtcNow - age;

        await context.Jobs
            .Where(x => x.IsRecurringJob == false && x.CurrentState == JobState.Failed && x.Completed < cutOffTime)
            .ExecuteDeleteAsync();
    }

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
            .Select(j => new RecurringJob(j.JobIdentifier, j.JobType!.Name, j.Description, j.CronExpression!, j.Created, j.Started, j.Completed))
            .ToListAsync();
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
                .SetProperty(p => p.FaultReason, _ => "Hung job")
                .SetProperty(p => p.CurrentState, _ => JobState.Failed));
    }

    private static bool StartedAfterLastFailure(Job job, DateTimeOffset started) => job.Completed is null || started >= job.Completed;

    private async Task<Job> ResilientGetJob(JobStateDataContext context, JobId jobId)
    {
        int retryCount = 0;

        retry:
        var job = await context.Jobs.SingleOrDefaultAsync(x => x.JobIdentifier == jobId.InnerId);
        if (job == null)
        {
            if (retryCount == 10)
                throw new InvalidOperationException("Unable to get job for state update");

            await Task.Delay(TimeSpan.FromSeconds(1));
            retryCount++;
            goto retry;
        }

        return job;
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
            var jobType = await jobStateDataContext.JobTypes
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Name == jobTypeName);

            if (jobType == null)
            {
                jobType = new JobType
                {
                    Name = jobTypeName
                };

                jobStateDataContext.JobTypes.Add(jobType);

                await jobStateDataContext.SaveChangesAsync();
            }

            JobTypeCache.TryAdd(jobTypeName, jobType.Id);

            return jobType.Id;
        }
        finally
        {
            ReadSemaphore.Release();
        }
    }
}