namespace Flowly.Jobs.Telemetry;

internal static class JobFailureKinds
{
    public const string Handler = "handler";

    public const string Deserialization = "deserialization";

    public const string StartDeadline = "start_deadline";

    public const string SendFailed = "send_failed";

    public const string Hung = "hung";

    public const string Missed = "missed";

    public const string Unknown = "unknown";
}
