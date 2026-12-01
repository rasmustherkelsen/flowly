using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;

namespace Flowly.Jobs.MessageHandlers;

[RetryPolicy(JobStateRetryPolicy.MaxRetries, JobStateRetryPolicy.DelaySeconds)]
[DefaultMessageTimeToLive(JobStateQueueTimeToLive.TimeToLive)]
internal class CreateRecurringJobStateHandler(IJobStateRepository jobStateRepository, ICustomJobStateRepository customJobStateRepository) : MessageHandler<FlowlysysCreateRecurringJobStateMessage>
{
    public override void Configure(HandlerQueueOptions options)
    {
        options.MaxConcurrentCalls = Environment.ProcessorCount;
    }

    public override async Task Handle(IMessageContext<FlowlysysCreateRecurringJobStateMessage> messageContext)
    {
        var storedJobId = await jobStateRepository.CreateRecurringJobState(messageContext.Message, new JobId());

        await customJobStateRepository.CreateCustomJobState(storedJobId);
    }
}