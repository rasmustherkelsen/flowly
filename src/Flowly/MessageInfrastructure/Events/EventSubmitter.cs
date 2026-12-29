using System.Diagnostics;
using Flowly.MessageInfrastructure.Events.Telemetry;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;

namespace Flowly.MessageInfrastructure.Events;

internal class EventSubmitter<TEvent>(
    IMessageBusClientRegistry clientRegistry,
    string topicName,
    string providerName,
    IEventPublisherInstrumentation publisherInstrumentation,
    ISendStepRunner sendStepRunner) : IEventSubmitter<TEvent>
{
    public Task Raise(TEvent @event, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
    {
        CustomMessageProperties.Validate(customProperties, nameof(customProperties));

        return sendStepRunner.HasMatchingSteps(@event!)
            ? sendStepRunner.Run(@event!, cancellationToken, () => RaiseCore(@event, cancellationToken, customProperties))
            : RaiseCore(@event, cancellationToken, customProperties);
    }

    private async Task RaiseCore(TEvent @event, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? customProperties)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var client = clientRegistry.GetTransportClient(providerName);
        var eventCapableClient = client.Require<IEventCapableMessageBusClient>(providerName);

        var messageId = Guid.NewGuid().ToString();
        using var activity = publisherInstrumentation.StartRaising(topicName, client.MessagingSystem, messageId);

        try
        {
            activity.ApplyTagsFrom(@event);

            var publisher = await eventCapableClient.CreateEventPublisher(topicName);
            await publisher.SendMessage(@event, new MessageProperties(messageId, string.Empty) { CustomProperties = customProperties ?? CustomMessageProperties.Empty },
                cancellationToken);
            activity.MarkSucceeded();
            publisherInstrumentation.RecordRaised(topicName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
        }
        catch
        {
            activity.MarkFailed();
            publisherInstrumentation.RecordFailed(topicName);
            throw;
        }
    }
}