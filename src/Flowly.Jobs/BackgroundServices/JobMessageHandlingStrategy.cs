using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.MessageInfrastructure.HandlerSteps;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.BackgroundServices;

internal class JobMessageHandlingStrategy<TMessage>(
    IServiceScopeFactory serviceScopeFactory,
    IHandlerStepRunner handlerStepRunner,
    ILogger<JobMessageHandlingStrategy<TMessage>> logger) : IMessageHandlingStrategy<TMessage>
    where TMessage : class, IJobMessage
{
    internal TimeSpan AliveSignalInterval { get; init; } = TimeSpan.FromSeconds(30);

    public async Task HandleMessage(IReceivedMessage<TMessage> receivedMessage, IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var jobId = ResolveJobId(receivedMessage);
        var jobHandler = serviceProvider.GetRequiredService<JobHandler<TMessage>>();
        var messageSender = serviceProvider.GetRequiredService<IMessageSender>();

        await messageSender.Send(new FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow, receivedMessage.Properties.RetryCount), cancellationToken);

        using var aliveSignalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var aliveSignalTask = SendAliveSignal(jobId, aliveSignalCts.Token);

        try
        {
            var context = new JobMessageContext<TMessage>(
                jobId,
                receivedMessage.Body,
                serviceProvider.GetRequiredService<IMessageSender>(),
                cancellationToken,
                receivedMessage.Properties);

            await handlerStepRunner.Run(
                receivedMessage.Body,
                receivedMessage.Properties,
                jobHandler.GetType(),
                serviceProvider,
                cancellationToken,
                () => jobHandler.Handle(context));
        }
        catch (Exception ex)
        {
            await aliveSignalCts.CancelAsync();
            await aliveSignalTask;
            throw new JobException(jobId, ex);
        }

        await aliveSignalCts.CancelAsync();
        await aliveSignalTask;

        await messageSender.Send(new FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, DateTime.UtcNow, EndedAttempt: receivedMessage.Properties.RetryCount), cancellationToken);
    }

    public async Task OnRetryScheduled(IReceivedMessage<TMessage> receivedMessage, DateTimeOffset scheduledTime, IServiceProvider serviceProvider, CancellationToken cancellationToken)
        => await serviceProvider.GetRequiredService<IMessageSender>().Send(new FlowlysysJobIsAliveMessage(ResolveJobId(receivedMessage), scheduledTime), cancellationToken);

    public async Task OnRetriesExhausted(IReceivedMessage<TMessage> receivedMessage, Exception exception, IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var jobId = exception is JobException je ? je.JobId : ResolveJobId(receivedMessage);
        var reason = exception is JobException je2 ? je2.InnerException?.Message ?? je2.Message : exception.Message;

        var messageSender = serviceProvider.GetRequiredService<IMessageSender>();
        await messageSender.Send(new FlowlysysJobFailedMessage(jobId, reason, DateTime.UtcNow, receivedMessage.Properties.RetryCount), cancellationToken);
        await receivedMessage.Complete(cancellationToken);
    }

    public Task OnMessageHandlingError(ILogger logger, IServiceProvider serviceProvider, ErrorDetails errorDetails)
    {
        logger.LogError(errorDetails.Exception, "Job handler infrastructure error on queue");
        return Task.CompletedTask;
    }

    private async Task SendAliveSignal(JobId jobId, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(AliveSignalInterval, cancellationToken);
                await TrySendAliveSignal(jobId, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TrySendAliveSignal(JobId jobId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = serviceScopeFactory.CreateAsyncScope();
            var messageSender = scope.ServiceProvider.GetRequiredService<IMessageSender>();
            await messageSender.Send(new FlowlysysJobIsAliveMessage(jobId, DateTime.UtcNow), cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The alive signal of job {JobId} could not be sent and is sent again after {AliveSignalInterval}", jobId.InnerId, AliveSignalInterval);
        }
    }

    private static JobId ResolveJobId(IReceivedMessage<TMessage> receivedMessage) => new(Guid.Parse(receivedMessage.Properties.MessageId));
}