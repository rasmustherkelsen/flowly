namespace Flowly.Jobs;

/// <summary>
///     Attribute to specify details for a recurring job handler.
/// </summary>
/// <param name="jobDescription">Recurring job description, providing a human-readable explanation of the job's purpose.</param>
/// <param name="cronExpression">
///     Cron expression defining the schedule for when the job should be executed. Allows for
///     flexible scheduling options.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RecurringJobAttribute(string jobDescription, string cronExpression) : Attribute
{
    /// <summary>
    ///     Gets the recurring job description, providing a human-readable explanation of the job's purpose.
    /// </summary>
    public string JobDescription { get; } = jobDescription;

    /// <summary>
    ///     Gets the cron expression defining the schedule for when the job should be executed. This allows for flexible
    ///     scheduling options, enabling the job to run at specific times, intervals, or according to complex schedules as
    ///     defined by the cron syntax. Supports CRON notation with 5 or 6 fields.
    /// </summary>
    public string CronExpression { get; } = cronExpression;

    /// <summary>
    ///     Gets or sets how many minutes a scheduled run may take before job maintenance marks it failed as overrunning. Zero,
    ///     the default, uses 30 minutes. Set it above the longest run you expect: a run marked failed that completes later is
    ///     recorded as completed again.
    /// </summary>
    public int MaxRunMinutes { get; set; }

    /// <summary>
    ///     Gets or sets how many minutes a due run may wait to start before job maintenance marks it failed as missed, for
    ///     example when no instance of the service hosting the handler is running. Zero, the default, uses 15 minutes.
    /// </summary>
    public int StartGraceMinutes { get; set; }
}