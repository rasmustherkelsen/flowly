using System.Collections.Concurrent;
using Flowly.Jobs;
using Flowly.Jobs.Model;

namespace Flowly.Dashboard.Tests.Fakes;

internal sealed class RecordingJobMessageSender : IJobMessageSender
{
    public ConcurrentQueue<RecordedSubmission> Submissions { get; } = [];

    public Func<Task<JobId>> OnQueueJob { get; set; } = () => Task.FromResult(new JobId());

    public Task<JobId> QueueJob<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
        where TMessage : IJobMessage
    {
        Submissions.Enqueue(new RecordedSubmission(typeof(TMessage), message, cancellationToken, customProperties));

        return OnQueueJob();
    }

    public Task StartRecurringJob(Guid jobId) => throw new NotSupportedException();
}
