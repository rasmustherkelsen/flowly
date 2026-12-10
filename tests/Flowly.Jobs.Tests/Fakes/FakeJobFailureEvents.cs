using Flowly.Jobs.Telemetry;

namespace Flowly.Jobs.Tests.Fakes;

internal sealed class FakeJobFailureEvents : IJobFailureEvents
{
    public List<RecordedFailure> Failures { get; } = [];

    public List<RecoveredJob> Recoveries { get; } = [];

    public void FailureRecorded(Guid jobIdentifier, string jobTypeName, string failureKind, bool recurring, int? endedAttempt) =>
        Failures.Add(new RecordedFailure(jobIdentifier, jobTypeName, failureKind, recurring, endedAttempt));

    public void HungJobRecovered(Guid jobIdentifier, string jobTypeName, bool recurring) => Recoveries.Add(new RecoveredJob(jobIdentifier, jobTypeName, recurring));

    internal sealed record RecordedFailure(Guid JobIdentifier, string JobTypeName, string FailureKind, bool Recurring, int? EndedAttempt);

    internal sealed record RecoveredJob(Guid JobIdentifier, string JobTypeName, bool Recurring);
}
