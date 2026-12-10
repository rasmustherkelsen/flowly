using Flowly.Jobs;
using Flowly.Jobs.BackgroundServices;
using Flowly.Jobs.Messages;
using Flowly.Jobs.RecurringJobs;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Registration;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly;

/// <summary>
///     Provides extension methods for registering recurring job handlers in the Flowly framework.
/// </summary>
public static class RecurringJobHandlerRegistrationExtensions
{
    /// <summary>
    ///     Registers a recurring job handler of type <typeparamref name="TRecurringJob" />. The job description and CRON
    ///     expression are resolved from the <see cref="RecurringJobAttribute" /> applied to
    ///     <typeparamref name="TRecurringJob" />, or from an override in
    ///     <see cref="RecurringJobHandler.Configure(RecurringJobHandlerOptions)" />. The framework registers an
    ///     execution-lane queue for the recurring job and sets up the background service that triggers the handler
    ///     according to the CRON schedule. Requires <see cref="JobStateTrackerRegistrationExtension.AddJobStateTracking" />
    ///     to have been called so that the recurring job state is persisted.
    /// </summary>
    /// <param name="flowlyBuilder">The Flowly builder to register the recurring job with.</param>
    /// <typeparam name="TRecurringJob">The recurring job handler type. Must inherit <see cref="RecurringJobHandler" />.</typeparam>
    /// <returns>The same <see cref="IFlowlyBuilder" /> instance for further configuration.</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the recurring job has no CRON expression, sets a negative <see cref="RecurringJobAttribute.MaxRunMinutes" /> or
    ///     <see cref="RecurringJobAttribute.StartGraceMinutes" />, sets a non-positive <see cref="RecurringJobHandlerOptions.MaxRunDuration" />
    ///     or <see cref="RecurringJobHandlerOptions.StartGracePeriod" />, or when its execution lane queue has the name of a message stream
    ///     registered on the same provider in this service (by <c>AddMessageRecorder</c> or <c>AddMessageStreamHandler</c>, in either order,
    ///     including through <see cref="QueueNameAttribute" />): a stream and a queue cannot share a name on one provider. The message names both
    ///     registrations and the provider.
    /// </exception>
    public static IFlowlyBuilder AddRecurringJob<TRecurringJob>(this IFlowlyBuilder flowlyBuilder) where TRecurringJob : RecurringJobHandler
    {
        var clientRegistry = ProviderNameResolver.GetRegistry(flowlyBuilder.Services);
        var primaryProviderName = clientRegistry.PrimaryProviderName;
        clientRegistry.GetClient<IMessageBusClient>(primaryProviderName);
        
        var executionLaneQueueName = flowlyBuilder.TopologyNameResolver.ResolveQueueName<FlowlysysRecurringJobsMessage>();
        QueueAndStreamNameRegistry.GetOrCreate(flowlyBuilder.Services)
            .AddQueue(primaryProviderName, executionLaneQueueName, $"AddRecurringJob<{typeof(TRecurringJob).Name}>() (execution lane)");

        using var serviceProvider = flowlyBuilder.Services.BuildServiceProvider();
        var resolvedOptions = RecurringJobHandlerOptionsResolver.Resolve<TRecurringJob>(serviceProvider, flowlyBuilder.Configuration);
        var queueRegistrar = serviceProvider.GetRequiredService<IQueueRegistrar>();
        
        queueRegistrar.Register(
            flowlyBuilder.Services, 
            executionLaneQueueName, 
            true, 
            primaryProviderName);

        flowlyBuilder.Services
            .AddSingleton(new RecurringJobHandlerBackgroundService<TRecurringJob>.RecurringJobSettings(
                resolvedOptions.JobDescription,
                typeof(TRecurringJob).Name,
                resolvedOptions.CronExpression)
            {
                MaxRunDuration = resolvedOptions.MaxRunDuration,
                StartGracePeriod = resolvedOptions.StartGracePeriod,
                Enabled = resolvedOptions.Enabled
            })
            .AddHostedService<RecurringJobHandlerBackgroundService<TRecurringJob>>()
            .AddScoped<TRecurringJob>();

        flowlyBuilder.AddMessageSubmitter<FlowlysysCreateRecurringJobStateMessage>();
        flowlyBuilder.AddJobStateSubmitters();

        return flowlyBuilder;
    }
}