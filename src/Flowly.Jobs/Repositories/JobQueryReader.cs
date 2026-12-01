using System.Linq.Expressions;
using Flowly.Jobs.DatabaseModel;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.Repositories;

internal sealed class JobQueryReader(IDbContextFactory<JobStateDataContext> jobStateDataContextFactory) : IJobQueryReader
{
    private static readonly Expression<Func<Job, JobInfo>> ToJobInfo = j => new JobInfo(
        j.JobIdentifier,
        j.JobTypeName,
        j.Description,
        j.CurrentState,
        j.Created,
        j.Started,
        j.Completed,
        j.FaultReason,
        j.RetryAttempt)
    {
        SubmittedBy = j.SubmittedBy,
        CorrelationId = j.CorrelationId
    };

    public async Task<IReadOnlyCollection<JobInfo>> GetJobs(CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        return await OneTimeJobs(context).Select(ToJobInfo).ToListAsync(cancellationToken);
    }

    public async Task<JobPage> QueryJobs(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        var items = ReadJobPage(jobQuery, cancellationToken);
        var totalCount = jobQuery.IncludeTotalCount ? CountJobs(jobQuery, cancellationToken) : Task.FromResult<int?>(null);

        await Task.WhenAll(items, totalCount);

        return new JobPage(await items, await totalCount);
    }

    public async Task<JobGroupPage> QueryJobGroups(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        jobQuery.EnsureGroupable();

        var items = ReadGroupPage(jobQuery, cancellationToken);
        var totalCount = jobQuery.IncludeTotalCount ? CountGroups(jobQuery, cancellationToken) : Task.FromResult<int?>(null);

        await Task.WhenAll(items, totalCount);

        return new JobGroupPage(await items, await totalCount);
    }

    public async Task<JobSubmitterPage> QuerySubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken)
    {
        var items = ReadSubmitterPage(jobSubmitterQuery, cancellationToken);
        var totalCount = jobSubmitterQuery.IncludeTotalCount ? CountSubmitters(jobSubmitterQuery, cancellationToken) : Task.FromResult<int?>(null);

        await Task.WhenAll(items, totalCount);

        return new JobSubmitterPage(await items, await totalCount);
    }

    public async Task<JobDetails?> GetJob(Guid jobIdentifier, JobQuery scope, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        return await Filter(OneTimeJobs(context), scope)
            .Where(j => j.JobIdentifier == jobIdentifier)
            .Select(j => new JobDetails(
                new JobInfo(
                    j.JobIdentifier,
                    j.JobTypeName,
                    j.Description,
                    j.CurrentState,
                    j.Created,
                    j.Started,
                    j.Completed,
                    j.FaultReason,
                    j.RetryAttempt)
                {
                    SubmittedBy = j.SubmittedBy,
                    CorrelationId = j.CorrelationId
                },
                context.CustomJobStates.Where(c => c.JobIdentifier == j.JobIdentifier).Select(c => c.CustomState).FirstOrDefault()))
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<JobInfo>> ReadJobPage(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        var ordered = Filter(OneTimeJobs(context), jobQuery)
            .OrderByDescending(j => j.Created)
            .ThenBy(j => j.JobIdentifier);

        var skipped = jobQuery.Skip > 0 ? ordered.Skip(jobQuery.Skip) : ordered;

        return await skipped.Take(jobQuery.EffectiveTake).Select(ToJobInfo).ToListAsync(cancellationToken);
    }

    private async Task<int?> CountJobs(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        return await Filter(OneTimeJobs(context), jobQuery).CountAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<JobGroupInfo>> ReadGroupPage(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        var ordered = Groups(context, jobQuery)
            .Select(g => new
            {
                g.Key.CorrelationId,
                g.Key.JobTypeName,
                FirstCreated = g.Min(j => j.Created),
                CreatedCount = g.Count(j => j.CurrentState == JobState.Created),
                StartedCount = g.Count(j => j.CurrentState == JobState.Started),
                CompletedCount = g.Count(j => j.CurrentState == JobState.Completed),
                FailedCount = g.Count(j => j.CurrentState == JobState.Failed)
            })
            .OrderByDescending(g => g.FirstCreated)
            .ThenBy(g => g.CorrelationId)
            .ThenBy(g => g.JobTypeName);

        var skipped = jobQuery.Skip > 0 ? ordered.Skip(jobQuery.Skip) : ordered;
        var rows = await skipped.Take(jobQuery.EffectiveTake).ToListAsync(cancellationToken);

        return rows
            .Select(g => new JobGroupInfo(g.CorrelationId!, g.JobTypeName, g.FirstCreated, g.CreatedCount, g.StartedCount, g.CompletedCount, g.FailedCount))
            .ToList();
    }

    private async Task<int?> CountGroups(JobQuery jobQuery, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        return await Groups(context, jobQuery).CountAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<string>> ReadSubmitterPage(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        var ordered = Submitters(context, jobSubmitterQuery).OrderBy(s => s);
        var skipped = jobSubmitterQuery.Skip > 0 ? ordered.Skip(jobSubmitterQuery.Skip) : ordered;

        return await skipped.Take(jobSubmitterQuery.EffectiveTake).ToListAsync(cancellationToken);
    }

    private async Task<int?> CountSubmitters(JobSubmitterQuery jobSubmitterQuery, CancellationToken cancellationToken)
    {
        await using var context = await jobStateDataContextFactory.CreateDbContextAsync(cancellationToken);

        return await Submitters(context, jobSubmitterQuery).CountAsync(cancellationToken);
    }

    private static IQueryable<Job> OneTimeJobs(JobStateDataContext context)
        => context.Jobs.AsNoTracking().Where(j => j.IsRecurringJob == false);

    private static IQueryable<IGrouping<GroupKey, Job>> Groups(JobStateDataContext context, JobQuery jobQuery)
    {
        var groups = Filter(OneTimeJobs(context), jobQuery with { States = null })
            .Where(j => j.CorrelationId != null)
            .GroupBy(j => new GroupKey { CorrelationId = j.CorrelationId, JobTypeName = j.JobTypeName });

        if (jobQuery.EffectiveStates is { } effectiveStates)
        {
            groups = groups.Where(HasJobInOneOf(effectiveStates.ToArray()));
        }

        return groups;
    }

    private static Expression<Func<IGrouping<GroupKey, Job>, bool>> HasJobInOneOf(JobState[] states)
        => g => g.Count(j => states.Contains(j.CurrentState)) > 0;

    private static IQueryable<string> Submitters(JobStateDataContext context, JobSubmitterQuery jobSubmitterQuery)
    {
        var submitters = OneTimeJobs(context)
            .Where(j => j.SubmittedBy != null)
            .Select(j => j.SubmittedBy!);

        if (!string.IsNullOrEmpty(jobSubmitterQuery.Prefix))
        {
            var prefix = jobSubmitterQuery.Prefix;
            submitters = submitters.Where(s => s.StartsWith(prefix));
        }

        return submitters.Distinct();
    }

    private static IQueryable<Job> Filter(IQueryable<Job> jobs, JobQuery jobQuery)
    {
        if (jobQuery.SubmittedBy is { } submittedBy)
        {
            jobs = jobs.Where(j => j.SubmittedBy == submittedBy);
        }

        if (jobQuery.CorrelationId is { } correlationId)
        {
            jobs = jobs.Where(j => j.CorrelationId == correlationId);
        }

        if (jobQuery.WithoutCorrelationId)
        {
            jobs = jobs.Where(j => j.CorrelationId == null);
        }

        if (jobQuery.JobTypeName is { } jobTypeName)
        {
            jobs = jobs.Where(j => j.JobTypeName == jobTypeName);
        }

        if (jobQuery.EffectiveStates is { } effectiveStates)
        {
            var states = effectiveStates.ToArray();
            jobs = jobs.Where(j => states.Contains(j.CurrentState));
        }

        return jobs;
    }

    private sealed class GroupKey
    {
        public string? CorrelationId { get; init; }

        public required string JobTypeName { get; init; }
    }
}
