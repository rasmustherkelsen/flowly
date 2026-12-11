using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Flowly.Jobs.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Repositories;

internal class JobAliveStatusRepository(IDbContextFactory<JobStateDataContext> jobStateDataContextFactory, IJobFailureEvents jobFailureEvents) : IJobAliveStatusRepository
{
    public async Task CreateJobAliveStatus(JobId jobId, DateTimeOffset lastAliveTimeStamp)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        if (await TryInsert(context, jobId, lastAliveTimeStamp) == false)
            await MoveForward(context, jobId, lastAliveTimeStamp);
    }

    public async Task SetJobAliveStatus(JobId jobId, DateTimeOffset lastAliveTimeStamp)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync();

        if (await MoveOrInsert(context, jobId, lastAliveTimeStamp))
            await ReturnHungJobToStarted(context, jobId, lastAliveTimeStamp);
    }

    private static async Task<bool> MoveOrInsert(JobStateDataContext context, JobId jobId, DateTimeOffset lastAliveTimeStamp)
    {
        if (await MoveForward(context, jobId, lastAliveTimeStamp))
            return true;

        if (await Exists(context, jobId) == false && await TryInsert(context, jobId, lastAliveTimeStamp))
            return true;

        return await MoveForward(context, jobId, lastAliveTimeStamp);
    }

    private async Task ReturnHungJobToStarted(JobStateDataContext context, JobId jobId, DateTimeOffset lastAliveTimeStamp)
    {
        var returned = await context.Jobs
            .Where(x => x.JobIdentifier == jobId.InnerId &&
                        x.IsRecurringJob == false &&
                        x.CurrentState == JobState.Failed &&
                        x.FaultReason == JobStateRepository.HungJobFaultReason &&
                        (x.EndedAttempt == null || x.EndedAttempt < x.RetryAttempt) &&
                        x.Completed < lastAliveTimeStamp)
            .ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CurrentState, _ => JobState.Started)
                .SetProperty(p => p.Completed, _ => null)
                .SetProperty(p => p.FaultReason, _ => null));

        if (returned == 0)
            return;

        var jobTypeName = await context.Jobs
            .AsNoTracking()
            .Where(x => x.JobIdentifier == jobId.InnerId)
            .Select(x => x.JobTypeName)
            .FirstOrDefaultAsync();

        if (jobTypeName is not null)
            jobFailureEvents.HungJobRecovered(jobId.InnerId, jobTypeName, false);
    }

    private static async Task<bool> TryInsert(JobStateDataContext context, JobId jobId, DateTimeOffset lastAliveTimeStamp)
    {
        context.JobAliveStatuses.Add(new JobAliveStatus
        {
            JobIdentifier = jobId.InnerId,
            LastAliveTimestamp = lastAliveTimeStamp
        });

        try
        {
            await context.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            if (await Exists(context, jobId) == false)
                throw;

            return false;
        }
    }

    private static async Task<bool> MoveForward(JobStateDataContext context, JobId jobId, DateTimeOffset lastAliveTimeStamp)
        => await context.JobAliveStatuses
            .Where(x => x.JobIdentifier == jobId.InnerId && x.LastAliveTimestamp < lastAliveTimeStamp)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.LastAliveTimestamp, lastAliveTimeStamp)) > 0;

    private static async Task<bool> Exists(JobStateDataContext context, JobId jobId)
        => await context.JobAliveStatuses.AnyAsync(x => x.JobIdentifier == jobId.InnerId);
}
