using System.Collections.Concurrent;

namespace Flowly.Dashboard.Tests.Fakes;

internal sealed class RecordingMessageSender : IMessageSender
{
    public ConcurrentQueue<RecordedSubmission> Submissions { get; } = [];

    public Func<Task> OnSend { get; set; } = () => Task.CompletedTask;

    public Task Send<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
    {
        Submissions.Enqueue(new RecordedSubmission(typeof(TMessage), message, cancellationToken, customProperties));

        return OnSend();
    }
}
