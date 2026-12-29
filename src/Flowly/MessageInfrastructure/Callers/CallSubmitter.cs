using System.Diagnostics;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;

namespace Flowly.MessageInfrastructure.Callers;

internal class CallSubmitter<TMessage, TReturn>(
    IMessageBusClientRegistry clientRegistry,
    string callQueueName,
    string returnQueueName,
    string providerName,
    TimeSpan timeout,
    IPendingCallRegistry<TReturn> pendingCallRegistry,
    ICallerInstrumentation callerInstrumentation,
    ISendStepRunner sendStepRunner) : ICallSubmitter<TMessage, TReturn>
    where TMessage : class, IReturns<TReturn>
    where TReturn : class
{
    public async Task<TReturn> Submit(TMessage message, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? customProperties = null)
    {
        CustomMessageProperties.Validate(customProperties, nameof(customProperties));

        if (!sendStepRunner.HasMatchingSteps(message))
        {
            return await SubmitCore(message, cancellationToken, customProperties);
        }

        TReturn? response = null;

        await sendStepRunner.Run(message, cancellationToken, async () => response = await SubmitCore(message, cancellationToken, customProperties));

        return response ?? throw new InvalidOperationException(
            $"A send step prevented the call of '{typeof(TMessage).Name}' from being sent, so there is no '{typeof(TReturn).Name}' reply to return. " +
            "Throw from the send step to reject the call instead of returning without calling next.");
    }

    private async Task<TReturn> SubmitCore(TMessage message, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? customProperties)
    {
        var client = clientRegistry.GetClient(providerName);
        var correlationId = Guid.NewGuid().ToString();
        var messageId = Guid.NewGuid().ToString();
        var startTimestamp = Stopwatch.GetTimestamp();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        using var activity = callerInstrumentation.StartCalling(callQueueName, client.MessagingSystem, messageId, correlationId);

        try
        {
            activity.ApplyTagsFrom(message);

            var responseTask = pendingCallRegistry.Register(correlationId, timeoutCts.Token);
            var sender = await client.CreateMessageBusSender(callQueueName);

            await sender.SendMessage(
                message,
                new MessageProperties(messageId, correlationId, ReplyTo: returnQueueName) { CustomProperties = customProperties ?? CustomMessageProperties.Empty },
                cancellationToken);

            var response = await responseTask;

            activity.MarkSucceeded();
            callerInstrumentation.RecordSucceeded(callQueueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);

            return response;
        }
        catch
        {
            activity.MarkFailed();
            callerInstrumentation.RecordFailed(callQueueName);
            throw;
        }
        finally
        {
            pendingCallRegistry.Remove(correlationId);
        }
    }
}
