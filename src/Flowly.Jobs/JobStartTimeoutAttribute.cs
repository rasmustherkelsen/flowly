using System.Reflection;

namespace Flowly.Jobs;

/// <summary>
///     Sets how long a queued job may wait for its handler to start, on a job message contract (a type implementing
///     <see cref="IJobMessage" />). Contracts without the attribute get <see cref="DefaultStartTimeout" /> (1 day, the same
///     as the default queue time to live). The deadline cannot be turned off, only made longer.
///     <para>
///         <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, CancellationToken, IReadOnlyDictionary{string, string})" /> stores the deadline (the time of queueing plus
///         <see cref="StartTimeout" />) with the job and on the job message. A job receiver that gets the message on its first
///         delivery after the deadline does not run the handler or the handler steps, reports the job
///         <see cref="JobState.Failed" /> and completes the message. The job tracker also fails a job that is still
///         <see cref="JobState.Created" /> five minutes after its deadline, which covers job messages that never reach a
///         receiver (for example because the broker expired them, or because sending them failed). A message that Flowly
///         retries or the broker redelivers runs even after the deadline, so a job that already started is never refused.
///     </para>
///     <para>
///         Set it at least as long as the queue time to live of the job handler (<see cref="DefaultMessageTimeToLiveAttribute" />
///         or <see cref="HandlerQueueOptions.DefaultMessageTimeToLive" />) and the longest backlog or receiver downtime the job
///         should survive; the job receiver logs a warning at startup when the queue time to live is shorter.
///     </para>
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class JobStartTimeoutAttribute : Attribute
{
    /// <summary>
    ///     The start timeout of job contracts without <see cref="JobStartTimeoutAttribute" />: 1 day.
    /// </summary>
    public static readonly TimeSpan DefaultStartTimeout = TimeSpan.FromDays(1);

    /// <summary>
    ///     The longest start timeout the attribute accepts: 3650 days.
    /// </summary>
    public static readonly TimeSpan MaxStartTimeout = TimeSpan.FromDays(3650);

    /// <summary>
    ///     Initializes a new instance of the <see cref="JobStartTimeoutAttribute" /> class.
    /// </summary>
    /// <param name="startTimeout">
    ///     How long a queued job may wait for its handler to start, as a string that <see cref="TimeSpan.TryParse(string, out TimeSpan)" />
    ///     accepts (for example <c>"02:00:00"</c> for 2 hours or <c>"7.00:00:00"</c> for 7 days). Must be greater than zero
    ///     and at most <see cref="MaxStartTimeout" />.
    /// </param>
    /// <exception cref="ArgumentException">
    ///     Thrown when <paramref name="startTimeout" /> cannot be parsed as a <see cref="TimeSpan" />, is not greater than
    ///     zero or is longer than <see cref="MaxStartTimeout" />. It surfaces when the attribute is read, at the latest when the
    ///     job submitter or job handler of the contract is registered.
    /// </exception>
    public JobStartTimeoutAttribute(string startTimeout)
    {
        if (!TimeSpan.TryParse(startTimeout, out var parsedStartTimeout))
            throw new ArgumentException($"Could not parse {nameof(startTimeout)} value '{startTimeout}' as a TimeSpan.", nameof(startTimeout));

        if (parsedStartTimeout <= TimeSpan.Zero || parsedStartTimeout > MaxStartTimeout)
            throw new ArgumentException(
                $"The {nameof(startTimeout)} value '{startTimeout}' must be greater than zero and at most {MaxStartTimeout.TotalDays} days. " +
                "A job start deadline cannot be turned off, only made longer.",
                nameof(startTimeout));

        StartTimeout = parsedStartTimeout;
    }

    /// <summary>
    ///     How long a queued job may wait for its handler to start.
    /// </summary>
    public TimeSpan StartTimeout { get; }

    internal static TimeSpan Resolve(Type jobMessageType)
        => jobMessageType.GetCustomAttribute<JobStartTimeoutAttribute>()?.StartTimeout ?? DefaultStartTimeout;
}
