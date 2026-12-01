using Flowly.Jobs.Messages;
using Flowly.Jobs.Senders;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs;

/// <summary>
///     Provides extension methods for registering job submitters in the Flowly framework.
/// </summary>
public static class SubmitterRegistrationExtensions
{
    extension(IFlowlyBuilder flowlyBuilder)
    {
        internal IFlowlyBuilder AddJobStateSubmitters()
        {
            flowlyBuilder
                .AddMessageSubmitter<FlowlysysCreateJobStateMessage>()
                .AddMessageSubmitter<FlowlysysUpdateJobStateMessage>()
                .AddMessageSubmitter<FlowlysysJobFailedMessage>()
                .AddMessageSubmitter<FlowlysysUpdateJobCustomStateMessage>()
                .AddMessageSubmitter<FlowlysysStartRecurringJobMessage>()
                .AddMessageSubmitter<FlowlysysJobIsAliveMessage>();

            return flowlyBuilder;
        }

        /// <summary>
        ///     Registers a job submitter for <typeparamref name="TMessage" /> so that jobs of that type can be enqueued
        ///     using <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, CancellationToken, IReadOnlyDictionary{string, string})" />. The target queue name is resolved from the
        ///     message contract via <see cref="QueueNameAttribute" /> or the auto-generated kebab-case convention. Also
        ///     registers the internal job state submitters required for lifecycle tracking. Calling this method more than
        ///     once for the same type is safe — subsequent calls are ignored.
        /// </summary>
        /// <typeparam name="TMessage">
        ///     The job message type. Must implement <see cref="IJobMessage" /> and be a reference type.
        /// </typeparam>
        /// <returns>The same <see cref="IFlowlyBuilder" /> instance for further configuration.</returns>
        /// <exception cref="ArgumentException">
        ///     Thrown when <typeparamref name="TMessage" /> has a <see cref="JobStartTimeoutAttribute" /> with an invalid value.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        ///     Thrown when the queue of <typeparamref name="TMessage" /> has the name of a message stream registered on the same provider in this service (by
        ///     <c>AddMessageRecorder</c> or <c>AddMessageStreamHandler</c>, in either order, including through
        ///     <see cref="QueueNameAttribute" />): a stream and a queue cannot share a name on one provider. The message names both
        ///     registrations and the provider.
        /// </exception>
        public IFlowlyBuilder AddJobSubmitter<TMessage>() where TMessage : class, IJobMessage
        {
            if (flowlyBuilder.Services.Any(s => s.ServiceType == typeof(IJobSubmitter<TMessage>)))
                return flowlyBuilder;

            _ = JobStartTimeoutAttribute.Resolve(typeof(TMessage));

            var queueName = flowlyBuilder.TopologyNameResolver.ResolveQueueName<TMessage>();
            var providerName = ProviderNameResolver.Resolve<IMessageBusClient>(flowlyBuilder.Services, typeof(TMessage));

            QueueAndStreamNameRegistry.GetOrCreate(flowlyBuilder.Services)
                .AddQueue(providerName, queueName, $"AddJobSubmitter<{typeof(TMessage).Name}>()");

            flowlyBuilder.Services
                .AddSingleton<IJobSubmitter<TMessage>>(serviceProvider => new JobSubmitter<TMessage>(
                    serviceProvider.GetRequiredService<IMessageBusClientRegistry>(),
                    queueName,
                    providerName,
                    serviceProvider.GetRequiredService<IMessageSender>(),
                    serviceProvider.GetRequiredService<ISubmitterInstrumentation>(),
                    serviceProvider.GetRequiredService<ISendStepRunner>(),
                    serviceProvider.GetService<ILogger<JobSubmitter<TMessage>>>(),
                    serviceProvider.GetService<IJobSubmitterIdentityProvider>()))
                .AddSingleton<IJobMessageSender, JobMessageSender>();

            FlowlySubmitterManifest.GetOrCreate(flowlyBuilder.Services)
                .Add(new DeferredSubmitterRegistration(typeof(TMessage), queueName, SubmitterKind.Job));

            flowlyBuilder.AddJobStateSubmitters();

            return flowlyBuilder;
        }
    }
}