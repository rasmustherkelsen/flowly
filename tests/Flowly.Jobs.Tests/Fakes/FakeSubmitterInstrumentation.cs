using System.Diagnostics;
using Flowly.MessageInfrastructure.Telemetry;

namespace Flowly.Jobs.Tests.Fakes;

internal sealed class FakeSubmitterInstrumentation : ISubmitterInstrumentation
{
    public List<(string QueueName, string MessagingSystem, string MessageId)> Started { get; } = [];
    public List<(string QueueName, double DurationMs)> Sent { get; } = [];
    public List<string> Failed { get; } = [];

    public bool IsEnabled => true;

    public Activity? StartSending(string queueName, string messagingSystem, string messageId)
    {
        Started.Add((queueName, messagingSystem, messageId));
        return null;
    }

    public void RecordSent(string queueName, double durationMs) => Sent.Add((queueName, durationMs));

    public void RecordFailed(string queueName) => Failed.Add(queueName);
}
