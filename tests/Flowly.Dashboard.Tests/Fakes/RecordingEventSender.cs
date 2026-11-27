using System.Collections.Concurrent;

namespace Flowly.Dashboard.Tests.Fakes;

internal sealed class RecordingEventSender : IEventSender
{
    public ConcurrentQueue<RecordedSubmission> Submissions { get; } = [];

    public Func<Task> OnRaiseEvent { get; set; } = () => Task.CompletedTask;

    public Task RaiseEvent<TEvent>(TEvent @event, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
    {
        Submissions.Enqueue(new RecordedSubmission(typeof(TEvent), @event, cancellationToken, customProperties));

        return OnRaiseEvent();
    }
}
