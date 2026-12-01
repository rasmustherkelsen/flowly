using System.Reflection;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Senders;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Registration;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowly;

/// <summary>
///     Provides extension methods for registering message recorders in the Flowly framework. A message recorder
///     resolves the target stream queue name and provider for a message type and registers the internal infrastructure
///     needed to record messages via <see cref="IMessageRecorder" />.
/// </summary>
public static class MessageRecorderRegistrationExtensions
{
    /// <summary>
    ///     Registers a message recorder for TMessage, enabling <see cref="IMessageRecorder.Record{TMessage}" /> to
    ///     publish onto the message type's stream queue. The stream queue name is resolved by the active
    ///     <see cref="ITopologyNameResolver" /> (override with <see cref="QueueNameAttribute" />) and retention limits
    ///     are read from <see cref="StreamRetentionAttribute" /> on the message contract. Throws
    ///     <see cref="InvalidOperationException" /> at registration time when the resolved provider's client does not
    ///     implement <see cref="IStreamCapableMessageBusClient" /> (for example Azure Service Bus, which has no stream
    ///     primitive).
    /// </summary>
    /// <param name="flowlyBuilder">The Flowly builder to register with.</param>
    /// <typeparam name="TMessage">The message contract type to record onto its stream.</typeparam>
    /// <returns>The <see cref="IFlowlyBuilder" /> for further configuration.</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the provider resolved for TMessage does not support message streaming, or when the stream has the
    ///     name of a queue registered on the same provider in this service (by a message, batch, call or job handler, or a
    ///     message, call or job submitter, in either order, including through <see cref="QueueNameAttribute" />): a stream and
    ///     a queue cannot share a name on one provider. When a message submitter for TMessage is already registered this
    ///     call is ignored, as before, and nothing is checked.
    /// </exception>
    public static IFlowlyBuilder AddMessageRecorder<TMessage>(this IFlowlyBuilder flowlyBuilder)
    {
        if (flowlyBuilder.Services.Any(s => s.ServiceType == typeof(IMessageSubmitter<TMessage>)))
            return flowlyBuilder;

        var queueName = flowlyBuilder.TopologyNameResolver.ResolveQueueName<TMessage>();
        var providerName = ProviderNameResolver.Resolve<IStreamCapableMessageBusClient>(flowlyBuilder.Services, typeof(TMessage));

        var partitionsAttribute = typeof(TMessage).GetCustomAttribute<StreamPartitionsAttribute>();
        if (partitionsAttribute != null)
            ThrowIfNotPartitionedStreamCapable(flowlyBuilder.Services, providerName, typeof(TMessage));

        QueueAndStreamNameRegistry.GetOrCreate(flowlyBuilder.Services)
            .AddStream(providerName, queueName, $"AddMessageRecorder<{typeof(TMessage).Name}>()");

        flowlyBuilder.Services
            .AddSingleton<IMessageSubmitter<TMessage>>(serviceProvider => new MessageSubmitter<TMessage>(
                serviceProvider.GetRequiredService<IMessageBusClientRegistry>(),
                queueName,
                providerName,
                serviceProvider.GetRequiredService<ISubmitterInstrumentation>(),
                serviceProvider.GetRequiredService<ISendStepRunner>(),
                isStream: true));

        flowlyBuilder.Services.TryAddSingleton<IMessageRecorder, MessageRecorder>();

        var retention = typeof(TMessage).GetCustomAttribute<StreamRetentionAttribute>();
        StreamQueueManifest.GetOrCreate(flowlyBuilder.Services)
            .MarkAsStream(queueName, retention?.MaxAgeSeconds, retention?.MaxLengthBytes, partitionsAttribute?.Count);

        FlowlySubmitterManifest.GetOrCreate(flowlyBuilder.Services)
            .Add(new DeferredSubmitterRegistration(typeof(TMessage), queueName, SubmitterKind.Stream));

        return flowlyBuilder.AddQueueRegistration(queueName, providerName: providerName);
    }

    internal static void ThrowIfNotPartitionedStreamCapable(IServiceCollection services, string providerName, Type messageType)
        => ProviderNameResolver.EnsureSupports<IPartitionedStreamCapableMessageBusClient>(services, messageType, providerName, "carries [StreamPartitions]");
}
