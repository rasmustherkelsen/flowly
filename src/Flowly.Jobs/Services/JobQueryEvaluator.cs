namespace Flowly.Jobs.Services;

internal static class JobQueryEvaluator
{
    internal static JobPage EvaluateJobs(IEnumerable<JobInfo> jobs, JobQuery jobQuery)
    {
        var matching = Filter(jobs, jobQuery).ToList();

        var items = matching
            .OrderByDescending(job => job.Created)
            .ThenBy(job => job.JobIdentifier)
            .Skip(jobQuery.Skip)
            .Take(jobQuery.EffectiveTake)
            .ToList();

        return new JobPage(items, jobQuery.IncludeTotalCount ? matching.Count : null);
    }

    internal static JobGroupPage EvaluateGroups(IEnumerable<JobInfo> jobs, JobQuery jobQuery)
    {
        jobQuery.EnsureGroupable();

        var states = jobQuery.EffectiveStates;

        var matching = Filter(jobs, jobQuery with { States = null })
            .Where(job => job.CorrelationId is not null)
            .GroupBy(job => (CorrelationId: job.CorrelationId!, job.JobTypeName))
            .Where(group => states is null || group.Any(job => states.Contains(job.CurrentState)))
            .Select(group => new JobGroupInfo(
                group.Key.CorrelationId,
                group.Key.JobTypeName,
                group.Min(job => job.Created),
                group.Count(job => job.CurrentState == JobState.Created),
                group.Count(job => job.CurrentState == JobState.Started),
                group.Count(job => job.CurrentState == JobState.Completed),
                group.Count(job => job.CurrentState == JobState.Failed)))
            .ToList();

        var items = matching
            .OrderByDescending(group => group.FirstCreated)
            .ThenBy(group => group.CorrelationId, StringComparer.Ordinal)
            .ThenBy(group => group.JobTypeName, StringComparer.Ordinal)
            .Skip(jobQuery.Skip)
            .Take(jobQuery.EffectiveTake)
            .ToList();

        return new JobGroupPage(items, jobQuery.IncludeTotalCount ? matching.Count : null);
    }

    internal static JobSubmitterPage EvaluateSubmitters(IEnumerable<JobInfo> jobs, JobSubmitterQuery jobSubmitterQuery)
    {
        var matching = jobs
            .Select(job => job.SubmittedBy)
            .OfType<string>()
            .Where(submittedBy => string.IsNullOrEmpty(jobSubmitterQuery.Prefix) || submittedBy.StartsWith(jobSubmitterQuery.Prefix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var items = matching
            .Order(StringComparer.Ordinal)
            .Skip(jobSubmitterQuery.Skip)
            .Take(jobSubmitterQuery.EffectiveTake)
            .ToList();

        return new JobSubmitterPage(items, jobSubmitterQuery.IncludeTotalCount ? matching.Count : null);
    }

    internal static JobDetails? EvaluateJob(IEnumerable<JobInfo> jobs, Guid jobIdentifier, JobQuery scope)
        => Filter(jobs, scope).FirstOrDefault(job => job.JobIdentifier == jobIdentifier) is { } job ? new JobDetails(job, null) : null;

    private static IEnumerable<JobInfo> Filter(IEnumerable<JobInfo> jobs, JobQuery jobQuery)
    {
        var states = jobQuery.EffectiveStates;

        return jobs
            .Where(job => jobQuery.SubmittedBy is null || job.SubmittedBy == jobQuery.SubmittedBy)
            .Where(job => jobQuery.CorrelationId is null || job.CorrelationId == jobQuery.CorrelationId)
            .Where(job => !jobQuery.WithoutCorrelationId || job.CorrelationId is null)
            .Where(job => jobQuery.JobTypeName is null || job.JobTypeName == jobQuery.JobTypeName)
            .Where(job => states is null || states.Contains(job.CurrentState));
    }
}
