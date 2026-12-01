using Flowly.Jobs.Model;

namespace Flowly.Jobs.Senders;

internal interface IJobSubmitter<in TMessage> where TMessage : IJobMessage
{
    Task<JobId> SubmitJob(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null);

    Task<JobId> SubmitJob(TMessage message, JobSubmitOptions jobSubmitOptions, CancellationToken cancellationToken = default);
}