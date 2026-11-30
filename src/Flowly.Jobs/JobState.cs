using System.Text.Json.Serialization;

namespace Flowly.Jobs;

/// <summary>
///     The lifecycle state of a tracked job, stored in the <c>Job</c> database table and surfaced via
///     <see cref="JobInfo.CurrentState" />.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobState
{
    /// <summary>
    ///     The job has been enqueued but not yet picked up by a handler.
    /// </summary>
    Created,

    /// <summary>
    ///     A handler has begun processing the job, or the job waits for a retry. A start that reaches the tracker after the
    ///     completion or failure of the same attempt does not return the job to this state.
    /// </summary>
    Started,

    /// <summary>
    ///     The handler finished processing the job successfully.
    /// </summary>
    Completed,

    /// <summary>
    ///     The job could not be completed: all retry attempts have been exhausted, the job was rejected as non-retryable, or
    ///     it showed no sign of life for 30 minutes and was considered hung (fault reason <c>Hung job</c>). A job that was
    ///     considered hung but is still running leaves this state when an alive signal newer than the moment it was marked
    ///     arrives, when it starts again or when it completes. A failure reported by
    ///     the handler is left by a start of a later attempt or a completion of the same or a later attempt.
    /// </summary>
    Failed
}