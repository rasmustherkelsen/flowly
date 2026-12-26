using System.Diagnostics;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;

namespace Flowly.MessageInfrastructure.Senders;

internal class MessageSubmitter<TMessage>(
    IMessageBusClientRegistry clientRegistry,
    string queueName,
    string providerName,
    ISubmitterInstrumentation submitterInstrumentation,
    ISendStepRunner sendStepRunner,
    bool isStream = false) : IMessageSubmitter<TMessage>
{
    public Task Submit(
        TMessage message,
        CancellationToken cancellationToken = default,
        string? partitionKey = null,
        IReadOnlyDictionary<string, string>? customProperties = null)
    {
        CustomMessageProperties.Validate(customProperties, nameof(customProperties));

        return sendStepRunner.HasMatchingSteps(message!)
            ? sendStepRunner.Run(message!, cancellationToken, () => SubmitCore(message, cancellationToken, partitionKey, customProperties))
            : SubmitCore(message, cancellationToken, partitionKey, customProperties);
    }

    private async Task SubmitCore(TMessage message, CancellationToken cancellationToken, string? partitionKey, IReadOnlyDictionary<string, string>? customProperties)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var client = clientRegistry.GetTransportClient(providerName);
        var messageId = Guid.NewGuid().ToString();
        using var activity = submitterInstrumentation.StartSending(queueName, client.MessagingSystem, messageId);

        try
        {
            activity.ApplyTagsFrom(message);

            var sender = await CreateSender(client);
            await sender.SendMessage(message, new MessageProperties(messageId, string.Empty, PartitionKey: partitionKey) { CustomProperties = customProperties ?? CustomMessageProperties.Empty },
                cancellationToken);
            activity.MarkSucceeded();
            submitterInstrumentation.RecordSent(queueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
        }
        catch
        {
            activity.MarkFailed();
            submitterInstrumentation.RecordFailed(queueName);
            throw;
        }
    }

    private Task<IMessageBusSender> CreateSender(ITransportClient client) => isStream
        ? client.Require<IStreamCapableMessageBusClient>(providerName).CreateStreamSender(queueName)
        : client.Require<IMessageBusClient>(providerName).CreateMessageBusSender(queueName);
}
