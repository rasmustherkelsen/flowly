using Flowly.Jobs.Messages;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Senders;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.MessageHandlers;

internal class StartRecurringJobMessageHandler(
    IJobStateRepository jobStateRepository,
    IRecurringJobInvoker recurringJobInvoker,
    ILogger<StartRecurringJobMessageHandler> logger) : MessageHandler<FlowlysysStartRecurringJobMessage>
{
    public override async Task Handle(IMessageContext<FlowlysysStartRecurringJobMessage> messageContext)
    {
        var jobs = await jobStateRepository.GetRecurringJobs();

        var recurringJob = jobs.SingleOrDefault(x => x.JobId == messageContext.Message.JobId);
        if (recurringJob == null)
        {
            logger.LogError("Unknown recurring job id: '{JobId}'. Stopping processing", messageContext.Message.JobId);
            return;
        }

        await recurringJobInvoker.Submit(recurringJob);
    }
}
