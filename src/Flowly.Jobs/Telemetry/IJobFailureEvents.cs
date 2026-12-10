namespace Flowly.Jobs.Telemetry;

/// <summary>
///     Reports the job state transitions an operator alerts on: a job, or a run of a recurring job, entering the <c>Failed</c> state, and a
///     job marked failed as hung that turns out to be alive. The events are logged whether or not telemetry is enabled; the matching counters
///     are recorded only when <see cref="FlowlyOptions.EnableTelemetry"/> is set.
/// </summary>
internal interface IJobFailureEvents
{
    /// <summary>Reports that a job entered the <c>Failed</c> state.</summary>
    /// <param name="jobIdentifier">The identifier of the job.</param>
    /// <param name="jobTypeName">The job type name.</param>
    /// <param name="failureKind">Why the job failed, one of <see cref="JobFailureKinds"/>.</param>
    /// <param name="recurring">Whether the job is a recurring job.</param>
    /// <param name="endedAttempt">The attempt that ended in failure, when known.</param>
    void FailureRecorded(Guid jobIdentifier, string jobTypeName, string failureKind, bool recurring, int? endedAttempt);

    /// <summary>Reports that a job marked failed as hung reported progress or completion.</summary>
    /// <param name="jobIdentifier">The identifier of the job.</param>
    /// <param name="jobTypeName">The job type name.</param>
    /// <param name="recurring">Whether the job is a recurring job.</param>
    void HungJobRecovered(Guid jobIdentifier, string jobTypeName, bool recurring);
}
