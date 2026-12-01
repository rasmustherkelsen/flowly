using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Receivers;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.StreamPartitions;
using Flowly.Registration;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly;

/// <summary>
///     Provides extension methods for registering message stream handlers in the Flowly framework.
/// </summary>
public static class MessageStreamHandlerRegistrationExtensions
{
    /// <summary>
    ///     Registers a <see cref="MessageStreamHandler{TMessage}" /> consuming the stream queue resolved for TMessage.
    ///     The handler must set <see cref="MessageStreamHandlerOptions.StartPosition" /> in its
    ///     <see cref="MessageStreamHandler{TMessage}.Configure" /> override — registration throws when no start
    ///     position is configured. Retry is opt-in via <see cref="RetryPolicyAttribute" /> on the handler class and
    ///     runs in-process; when retries are exhausted the handler halts consumption (holding the failed batch) rather than
    ///     skipping it. Throws <see cref="InvalidOperationException" /> at registration time when the resolved
    ///     provider's client does not implement <see cref="IStreamCapableMessageBusClient" /> (for example Azure Service
    ///     Bus, which has no stream primitive), when THandler is already registered for TMessage, when a
    ///     <see cref="MessageStreamCheckpoint{TMessage}" /> is registered against an InMemory-backed stream, or when
    ///     TMessage carries <see cref="StreamPartitionsAttribute" /> but the resolved provider's client does not
    ///     implement <see cref="IPartitionedStreamCapableMessageBusClient" />.
    /// </summary>
    /// <param name="flowlyBuilder">The Flowly builder to register with.</param>
    /// <typeparam name="TMessage">The message contract type consumed from the stream.</typeparam>
    /// <typeparam name="THandler">The handler type processing the stream.</typeparam>
    /// <returns>The <see cref="IFlowlyBuilder" /> for further configuration.</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the provider resolved for TMessage does not support message streaming, when THandler does not
    ///     configure a start position, when THandler is already registered for TMessage, or when a
    ///     <see cref="MessageStreamCheckpoint{TMessage}" /> is registered against an InMemory-backed stream, or when the
    ///     stream has the name of a queue registered on the same provider in this service (by a message, batch, call or job
    ///     handler, or a message, call or job submitter, in either order): a stream and a queue cannot share a name on one
    ///     provider.
    /// </exception>
    public static IFlowlyBuilder AddMessageStreamHandler<TMessage, THandler>(this IFlowlyBuilder flowlyBuilder)
        where THandler : MessageStreamHandler<TMessage>
        where TMessage : class
    {
        if (flowlyBuilder.Services.Any(s =>
                s.ServiceType == typeof(MessageStreamHandlerSettings<TMessage, THandler>) ||
                s.ServiceType == typeof(PartitionedMessageStreamHandlerSettings<TMessage, THandler>)))
            throw new InvalidOperationException(
                $"{typeof(THandler).Name} is already registered as a message stream handler for {typeof(TMessage).Name}. " +
                "Registering the same handler type twice is not supported.");

        var providerName = ProviderNameResolver.Resolve<IStreamCapableMessageBusClient>(flowlyBuilder.Services, typeof(TMessage));

        var client = ProviderNameResolver.GetRegistry(flowlyBuilder.Services).GetClient<IStreamCapableMessageBusClient>(providerName);
        if (client.MessagingSystem == "in-memory" && flowlyBuilder.Services.Any(s => s.ServiceType == typeof(MessageStreamCheckpoint<TMessage>)))
            throw new InvalidOperationException(
                $"A {nameof(MessageStreamCheckpoint<TMessage>)}<{typeof(TMessage).Name}> is registered, but InMemory-backed streams do not " +
                "support checkpointing — the underlying log has no cross-restart persistence of its own, so a persisted position would " +
                "point at data that no longer exists after a restart.");

        var resolved = MessageStreamHandlerOptionsResolver.Resolve<THandler, TMessage>(flowlyBuilder.TopologyNameResolver);

        QueueAndStreamNameRegistry.GetOrCreate(flowlyBuilder.Services)
            .AddStream(providerName, resolved.QueueName, $"AddMessageStreamHandler<{typeof(TMessage).Name}, {typeof(THandler).Name}>()");

        StreamQueueManifest
            .GetOrCreate(flowlyBuilder.Services)
            .MarkAsStream(resolved.QueueName, resolved.MaxAgeSeconds, resolved.MaxLengthBytes, resolved.PartitionCount);

        flowlyBuilder.Services.AddScoped<THandler>();
        StreamPartitionStateRegistry.GetOrCreate(flowlyBuilder.Services);

        if (resolved.PartitionCount is { } partitionCount)
        {
            MessageRecorderRegistrationExtensions.ThrowIfNotPartitionedStreamCapable(flowlyBuilder.Services, providerName, typeof(TMessage));

            flowlyBuilder.Services
                .AddSingleton(new PartitionedMessageStreamHandlerSettings<TMessage, THandler>(
                    resolved.QueueName,
                    providerName,
                    typeof(THandler).Name,
                    resolved.ConsumerName,
                    partitionCount,
                    resolved.StartPosition,
                    resolved.MaxMessagesBeforeProcessing,
                    resolved.MaxWaitTime,
                    resolved.MaxRetries,
                    resolved.RetryDelaySeconds))
                .AddHostedService<PartitionedMessageStreamProcessingBackgroundService<TMessage, THandler>>();
        }
        else
        {
            flowlyBuilder.Services
                .AddSingleton(new MessageStreamHandlerSettings<TMessage, THandler>(
                    resolved.QueueName,
                    providerName,
                    typeof(THandler).Name,
                    resolved.ConsumerName,
                    resolved.StartPosition,
                    resolved.MaxMessagesBeforeProcessing,
                    resolved.MaxWaitTime,
                    resolved.MaxRetries,
                    resolved.RetryDelaySeconds))
                .AddHostedService<MessageStreamProcessingBackgroundService<TMessage, THandler>>();
        }

        return flowlyBuilder.AddQueueRegistration(resolved.QueueName, providerName: providerName);
    }
}
