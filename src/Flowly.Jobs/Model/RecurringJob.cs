using Cronos;

namespace Flowly.Jobs.Model;

internal class RecurringJob
{
    public RecurringJob(
        Guid jobId,
        string jobTypeName,
        string description,
        string cronExpression,
        DateTimeOffset created,
        DateTimeOffset? started,
        DateTimeOffset? completed,
        DateTimeOffset? triggered = null,
        bool enabled = true)
    {
        JobId = jobId;
        JobTypeName = jobTypeName;
        Description = description;
        CronExpression = cronExpression;
        Created = created;
        Started = started;
        Completed = completed;
        Triggered = triggered;
        Enabled = enabled;
    }

    public static readonly TimeSpan TriggerExpiry = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan DefaultMaxRunDuration = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan DefaultStartGracePeriod = TimeSpan.FromMinutes(15);

    public Guid JobId { get; }

    public string JobTypeName { get; }

    public string Description { get; }

    public string CronExpression { get; }

    public DateTimeOffset Created { get; }

    public DateTimeOffset? Started { get; }

    public DateTimeOffset? Completed { get; }

    public DateTimeOffset? Triggered { get; }

    public bool Enabled { get; }

    public static TimeSpan MaxRunDurationOrDefault(int? maxRunDurationSeconds)
        => maxRunDurationSeconds is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : DefaultMaxRunDuration;

    public static TimeSpan StartGracePeriodOrDefault(int? startGracePeriodSeconds)
        => startGracePeriodSeconds is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : DefaultStartGracePeriod;

    public bool IsTriggerPending(DateTimeOffset now)
        => Triggered is { } triggered && now - triggered < TriggerExpiry;

    public bool IsDue()
    {
        if (Started != null && Completed == null)
            return false;
        
        var cronExpression = Cronos.CronExpression.Parse(CronExpression, CronExpression.Split(' ').Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
        var nextOccurrence = cronExpression.GetNextOccurrence((Completed ?? Created).UtcDateTime, TimeZoneInfo.Utc);
        
        return nextOccurrence <= DateTime.UtcNow;
    }
}