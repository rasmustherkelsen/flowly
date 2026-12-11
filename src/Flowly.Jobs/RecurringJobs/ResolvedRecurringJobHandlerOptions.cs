namespace Flowly.Jobs.RecurringJobs;

internal sealed record ResolvedRecurringJobHandlerOptions(
    string JobDescription,
    string CronExpression,
    TimeSpan? MaxRunDuration = null,
    TimeSpan? StartGracePeriod = null,
    bool Enabled = true);