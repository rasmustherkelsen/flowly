using System.Collections.Concurrent;

namespace Flowly.Dashboard.Tests.Fakes;

internal sealed class RecordingMessageCaller : IMessageCaller
{
    public ConcurrentQueue<RecordedSubmission> Submissions { get; } = [];

    public ConcurrentQueue<Type> ReturnTypes { get; } = [];

    public Func<Task<object?>> OnCall { get; set; } = () => Task.FromResult<object?>(null);

    public Task<TReturn> Call<TMessage, TReturn>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
        where TMessage : class, IReturns<TReturn>
        where TReturn : class
    {
        Submissions.Enqueue(new RecordedSubmission(typeof(TMessage), message, cancellationToken, customProperties));
        ReturnTypes.Enqueue(typeof(TReturn));

        return CastResult<TReturn>(OnCall());
    }

    private static async Task<TReturn> CastResult<TReturn>(Task<object?> result) where TReturn : class => (TReturn)(await result)!;
}
