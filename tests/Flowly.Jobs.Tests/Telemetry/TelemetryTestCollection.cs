namespace Flowly.Jobs.Tests.Telemetry;

[CollectionDefinition(Name, DisableParallelization = true)]
public class TelemetryTestCollection
{
    public const string Name = "Flowly.Jobs telemetry (ActivityListener)";
}
