using System.Diagnostics;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.MessageInfrastructure.BackgroundServices;

internal class BatchProcessingBackgroundService<TMessage>(
    IMessageBusClientRegistry clientRegistry,
    IHandlerSettings<TMessage> handlerSettings,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<BatchProcessingBackgroundService<TMessage>> logger,
    IHandlerInstrumentation handlerInstrumentation) : MessageProcessingBackgroundServiceBase<TMessage> where TMessage : class
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        {
            await using var scope = serviceScopeFactory.CreateAsyncScope();
            var messageHandlerForLog = scope.ServiceProvider.GetRequiredService<BatchMessageHandler<TMessage>>();
            logger.LogInformation("{MessageHandlerName} batch waiting for messages on queue '{QueueName}'", messageHandlerForLog.GetType().Name, handlerSettings.QueueName);
        }

        var client = clientRegistry.GetClient(handlerSettings.ProviderName);
        var messagingSystem = client.MessagingSystem;
        await using var receiver = await client.CreateReceiver(handlerSettings.QueueName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var receivedMessages = await receiver.ReceiveMessages<TMessage>(handlerSettings.MaxMessagesBeforeProcessing, handlerSettings.MaxWaitTime, stoppingToken);

                if (receivedMessages.Count == 0) continue;

                await using var scope = serviceScopeFactory.CreateAsyncScope();
                var messageHandler = scope.ServiceProvider.GetRequiredService<BatchMessageHandler<TMessage>>();
                var handlerName = messageHandler.GetType().Name;

                handlerInstrumentation.RecordReceived(handlerName, handlerSettings.QueueName, receivedMessages.Count);
                logger.LogInformation("{MessageHandlerName} received {ReceivedMessagesCount} messages", handlerName, receivedMessages.Count);
                var links = handlerInstrumentation.IsEnabled ? BuildActivityLinks(receivedMessages) : [];

                var startTimestamp = Stopwatch.GetTimestamp();
                using var activity = handlerInstrumentation.StartHandling(handlerName, handlerSettings.QueueName, messagingSystem, GetFirstProperties(receivedMessages), links);

                if (handlerSettings.MaxRetries == 0)
                    await HandleAtMostOnce(messageHandler, handlerName, receivedMessages, receiver, activity, startTimestamp, stoppingToken);
                else
                    await HandleWithRetry(messageHandler, handlerName, receivedMessages, receiver, activity, startTimestamp, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Unexpected error in batch message processing loop for queue '{QueueName}'", handlerSettings.QueueName);
            }
        }
    }

    private async Task HandleAtMostOnce(
        BatchMessageHandler<TMessage> messageHandler,
        string handlerName,
        IReadOnlyCollection<IReceivedMessage<TMessage>> receivedMessages,
        IMessageBusReceiver receiver,
        Activity? activity,
        long startTimestamp,
        CancellationToken cancellationToken)
    {
        await receiver.CompleteMessages(receivedMessages, cancellationToken);

        try
        {
            await messageHandler.Handle(CreateBatchContext(receivedMessages, cancellationToken));
            activity.MarkSucceeded();
            handlerInstrumentation.RecordSucceeded(handlerName, handlerSettings.QueueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, receivedMessages.Count);
            logger.LogInformation("{MessageHandlerName} completed {ReceivedMessagesCount} messages", handlerName, receivedMessages.Count);
        }
        catch (Exception e)
        {
            activity.MarkFailed();
            handlerInstrumentation.RecordFailed(handlerName, handlerSettings.QueueName, receivedMessages.Count);
            logger.LogError(e, "{MessageHandlerName} failed processing {ReceivedMessagesCount} messages (at-most-once — messages will not be redelivered)", handlerName, receivedMessages.Count);
        }
    }

    private async Task HandleWithRetry(
        BatchMessageHandler<TMessage> messageHandler,
        string handlerName,
        IReadOnlyCollection<IReceivedMessage<TMessage>> receivedMessages,
        IMessageBusReceiver receiver,
        Activity? activity,
        long startTimestamp,
        CancellationToken cancellationToken)
    {
        try
        {
            await messageHandler.Handle(CreateBatchContext(receivedMessages, cancellationToken));
            await receiver.CompleteMessages(receivedMessages, cancellationToken);
            activity.MarkSucceeded();
            handlerInstrumentation.RecordSucceeded(handlerName, handlerSettings.QueueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, receivedMessages.Count);
            logger.LogInformation("{MessageHandlerName} completed {ReceivedMessagesCount} messages", handlerName, receivedMessages.Count);
        }
        catch (Exception e)
        {
            var currentRetry = GetMaxRetryCount(receivedMessages);

            if (currentRetry < handlerSettings.MaxRetries)
            {
                await RepublishBatchForRetry(receivedMessages, currentRetry + 1, cancellationToken);
                activity.MarkRetried();
                handlerInstrumentation.RecordRetried(handlerName, handlerSettings.QueueName, receivedMessages.Count);
                logger.LogWarning(e, "{MessageHandlerName} batch handling failed, retrying {Count} messages (attempt {Next}/{Max})",
                    handlerName, receivedMessages.Count, currentRetry + 1, handlerSettings.MaxRetries);
            }
            else
            {
                activity.MarkFailed();
                handlerInstrumentation.RecordFailed(handlerName, handlerSettings.QueueName, receivedMessages.Count);
                logger.LogError(e, "{MessageHandlerName} batch handling failed after {MaxRetries} retries, discarding {Count} messages",
                    handlerName, handlerSettings.MaxRetries, receivedMessages.Count);
            }

            await receiver.CompleteMessages(receivedMessages, cancellationToken);
        }
    }

    private async Task RepublishBatchForRetry(IReadOnlyCollection<IReceivedMessage<TMessage>> messages, int retryCount, CancellationToken cancellationToken)
    {
        var scheduledTime = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(handlerSettings.RetryDelaySeconds);
        var client = clientRegistry.GetClient(handlerSettings.ProviderName);
        var sender = await client.CreateMessageBusSender(handlerSettings.QueueName);
        var sendTasks = new Task[messages.Count];
        var index = 0;

        foreach (var message in messages)
        {
            sendTasks[index++] = sender.SendMessage(
                message.Body,
                message.Properties with { RetryCount = retryCount, ScheduledEnqueueTime = scheduledTime },
                cancellationToken);
        }

        await Task.WhenAll(sendTasks);
    }

    private static BatchMessageContext<TMessage> CreateBatchContext(IReadOnlyCollection<IReceivedMessage<TMessage>> receivedMessages, CancellationToken cancellationToken)
    {
        var bodies = new TMessage[receivedMessages.Count];
        var properties = new MessageProperties[receivedMessages.Count];
        var index = 0;

        foreach (var receivedMessage in receivedMessages)
        {
            bodies[index] = receivedMessage.Body;
            properties[index] = receivedMessage.Properties;
            index++;
        }

        return new BatchMessageContext<TMessage>(bodies, cancellationToken, properties);
    }

    private static IReadOnlyList<ActivityLink> BuildActivityLinks(IReadOnlyCollection<IReceivedMessage<TMessage>> receivedMessages)
    {
        List<ActivityLink>? links = null;

        foreach (var receivedMessage in receivedMessages)
        {
            var context = ActivityContextParser.Parse(receivedMessage.Properties);
            if (context == default)
            {
                continue;
            }

            links ??= new List<ActivityLink>(receivedMessages.Count);
            links.Add(new ActivityLink(context));
        }

        return links ?? (IReadOnlyList<ActivityLink>)[];
    }

    private static int GetMaxRetryCount(IReadOnlyCollection<IReceivedMessage<TMessage>> receivedMessages)
    {
        var maxRetry = 0;

        foreach (var receivedMessage in receivedMessages)
        {
            if (receivedMessage.Properties.RetryCount > maxRetry)
            {
                maxRetry = receivedMessage.Properties.RetryCount;
            }
        }

        return maxRetry;
    }

    private static MessageProperties GetFirstProperties(IReadOnlyCollection<IReceivedMessage<TMessage>> receivedMessages)
    {
        if (receivedMessages is IReadOnlyList<IReceivedMessage<TMessage>> list)
        {
            return list[0].Properties;
        }

        foreach (var receivedMessage in receivedMessages)
        {
            return receivedMessage.Properties;
        }

        return MessageProperties.Empty;
    }
}