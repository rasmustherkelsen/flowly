using Flowly.Jobs.Messages;
using Flowly.Jobs.Repositories;

namespace Flowly.Jobs.MessageHandlers;

[RetryPolicy(JobStateRetryPolicy.MaxRetries, JobStateRetryPolicy.DelaySeconds)]
internal class JobIsAliveMessageHandler(IJobAliveStatusRepository jobAliveStatusRepository) : MessageHandler<FlowlysysJobIsAliveMessage>
{
    public override void Configure(HandlerQueueOptions options)
    {
        options.MaxConcurrentCalls = Environment.ProcessorCount;
    }

    public override async Task Handle(IMessageContext<FlowlysysJobIsAliveMessage> messageContext)
    {
        await jobAliveStatusRepository.SetJobAliveStatus(messageContext.Message.JobId, messageContext.Message.TimeStamp);
    }
}