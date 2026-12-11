using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;

namespace Flowly.Tool.Tests.Fakes;

internal sealed class FakeEventCapableMessageBusClient : IMessageBusClient, IEventCapableMessageBusClient
{
    public string MessagingSystem => "fake";

    public static void RegisterOn(IFlowlyBuilder builder, string providerName = "azure-service-bus")
    {
        var clientRegistry = builder.Services
            .Where(s => s.ServiceType == typeof(IMessageBusClientRegistry))
            .Select(s => s.ImplementationInstance)
            .OfType<IMessageBusClientRegistry>()
            .First();

        clientRegistry.Register(providerName, new FakeEventCapableMessageBusClient(), null);
        TransportRegistrationHelper.RegisterProviderManifest(builder.Services, clientRegistry, providerName, "AzureServiceBus");
    }

    public Task<IMessageBusSender> CreateMessageBusSender(string queueName)
        => throw new NotSupportedException();

    public Task<IMessageBusReceiver> CreateReceiver(string queueName)
        => throw new NotSupportedException();

    public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options)
        => throw new NotSupportedException();

    public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options)
        => throw new NotSupportedException();

    public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName)
        => throw new NotSupportedException();

    public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<IMessageBusSender> CreateEventPublisher(string topicName)
        => throw new NotSupportedException();

    public Task<IMessageBusProcessor<TEvent>> CreateEventProcessor<TEvent>(string topicName, string subscriptionName, MessageBusProcessorOptions options)
        => throw new NotSupportedException();

    public Task<IMessageBusSender> CreateEventRetrySender(string topicName, string subscriptionName)
        => throw new NotSupportedException();

    public Task<IDeadLetterReceiver> CreateEventSubscriptionDeadLetterReceiver(string topicName, string subscriptionName)
        => throw new NotSupportedException();

    public Task<long> GetEventSubscriptionDeadLetterMessageCount(string topicName, string subscriptionName, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
}
