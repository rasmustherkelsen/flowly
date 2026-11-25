using Flowly.Jobs.DatabaseModel;
using Flowly.Jobs.Model;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Repositories;

internal class JobAliveStatusRepository(IDbContextFactory<JobStateDataContext> jobStateDataContextFactory) : IJobAliveStatusRepository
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

        if (await MoveForward(context, jobId, lastAliveTimeStamp))
            return;

        if (await Exists(context, jobId) == false && await TryInsert(context, jobId, lastAliveTimeStamp))
            return;

        await MoveForward(context, jobId, lastAliveTimeStamp);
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
