namespace Flowly.Jobs;

/// <summary>
///     Options for configuring a recurring job handler. This class is used to specify the job description and the cron
///     expression that defines the schedule for the recurring job. The job description is a human-readable string that
///     describes the purpose of the job, while the cron expression is a string that follows the cron syntax to define the
///     schedule on which the job should run. These options can be set either through attributes applied to the recurring
///     job handler class or through a configuration method in the recurring job handler base class. The resolved options
///     are used by the framework to register and schedule the recurring job according to the specified settings.
/// </summary>
public class RecurringJobHandlerOptions
{
    /// <summary>
    ///     Gets or sets the description of the recurring job. This is a human-readable string that describes the purpose of
    ///     the job. The job description can be set using the RecurringJobAttribute or by overriding the Configure method in
    ///     the RecurringJobHandler class. If not explicitly set, the framework may attempt to derive a default description
    ///     based on the handler type or other attributes such as DescriptionAttribute. The job description is used for
    ///     informational purposes and can help with monitoring and managing recurring jobs in the system.
    /// </summary>
    public string? JobDescription { get; set; }

    /// <summary>
    ///     Gets or sets the cron expression that defines the schedule for the recurring job. The cron expression supports 5 or
    ///     6 fields.
    /// </summary>
    public string? CronExpression { get; set; }

    /// <summary>
    ///     Gets or sets how long a scheduled run may take before job maintenance marks it failed as overrunning. When
    ///     <see langword="null" />, 30 minutes is used. Overrides <see cref="RecurringJobAttribute.MaxRunMinutes" />. The
    ///     value must be positive.
    /// </summary>
    public TimeSpan? MaxRunDuration { get; set; }

    /// <summary>
    ///     Gets or sets how long a due run may wait to start before job maintenance marks it failed as missed. When
    ///     <see langword="null" />, 15 minutes is used. Overrides <see cref="RecurringJobAttribute.StartGraceMinutes" />. The
    ///     value must be positive.
    /// </summary>
    public TimeSpan? StartGracePeriod { get; set; }

    /// <summary>
    ///     Gets or sets whether the recurring job is scheduled. Defaults to <see langword="true" />. A disabled recurring job
    ///     keeps its row in the job database, is shown as disabled, is never started and is not checked for missed or
    ///     overrunning runs.
    /// </summary>
    public bool Enabled { get; set; } = true;
}