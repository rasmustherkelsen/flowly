using System.Reflection;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Callers;
using Flowly.MessageInfrastructure.MessageHandlingStrategies;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Registration;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly;

/// <summary>
///     Provides extension methods for registering call handlers and call submitters in the Flowly framework.
/// </summary>
public static class CallHandlerRegistrationExtensions
{
    /// <summary>
    ///     Registers a call handler for the specified message type. The handler receives call messages on the
    ///     call queue and routes the response back to the originating caller's reply queue.
    ///     Supports the same queue-level configuration as <see cref="MessageHandlerRegistrationExtensions.AddMessageHandler{TMessage,THandler}" />:
    ///     retry policy, queue name overrides, concurrency, and provider affinity.
    /// </summary>
    /// <param name="flowlyBuilder">The Flowly builder.</param>
    /// <typeparam name="TMessage">
    ///     The call message type. Must implement <see cref="IReturns{TReturn}" /> for some
    ///     <c>TReturn</c>.
    /// </typeparam>
    /// <typeparam name="THandler">The call handler implementation type.</typeparam>
    /// <returns>The same <see cref="IFlowlyBuilder" /> for further configuration.</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the call queue of <typeparamref name="TMessage" /> has the name of a message stream registered on the same provider in this service (by
    ///     <c>AddMessageRecorder</c> or <c>AddMessageStreamHandler</c>, in either order, including through
    ///     <see cref="QueueNameAttribute" />): a stream and a queue cannot share a name on one provider. The message names both
    ///     registrations and the provider.
    /// </exception>
    public static IFlowlyBuilder AddCallHandler<TMessage, THandler>(this IFlowlyBuilder flowlyBuilder)
        where TMessage : class
        where THandler : class
    {
        var returnType = GetReturnType(typeof(TMessage));

        var registerMethod = typeof(CallHandlerRegistrationExtensions)
            .GetMethod(nameof(RegisterCallHandler), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typeof(TMessage), typeof(THandler), returnType);

        registerMethod.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [flowlyBuilder], null);

        return flowlyBuilder;
    }

    /// <summary>
    ///     Registers a call submitter for <typeparamref name="TMessage" /> so that calls can be made using
    ///     <see cref="IMessageCaller.Call{TMessage,TReturn}" />. Stands up a background listener on the per-instance
    ///     reply queue of the message's call queue, one listener per reply queue also when several call messages share a
    ///     return type, and registers <see cref="IMessageCaller" /> in the DI container. Registering the same message
    ///     again does not start a second listener.
    ///     Requires <see cref="FlowlyOptions.InstanceName" /> to be set; throws
    ///     <see cref="InvalidOperationException" /> if it is not.
    ///     Also declares the call/request queue's topology at this process's own startup (with default queue
    ///     settings), mirroring the reply queue declaration below — this means a caller no longer depends on the
    ///     <see cref="CallHandler{TMessage,TReturn}" /> process having started first to avoid its first call being
    ///     silently dropped by the broker. If the corresponding <c>CallHandler</c> overrides
    ///     <c>DefaultMessageTimeToLiveAttribute</c> or <c>DeadLetterOnMessageExpirationAttribute</c> away from their
    ///     defaults, whichever of the two processes starts second may fail at startup with a queue-argument
    ///     mismatch (RabbitMQ) — the submitter has no way to see handler-level attributes to match them.
    /// </summary>
    /// <param name="flowlyBuilder">The Flowly builder.</param>
    /// <param name="configure">Optional delegate to configure per-submitter options such as the call timeout.</param>
    /// <typeparam name="TMessage">
    ///     The call message type. Must implement <see cref="IReturns{TReturn}" /> for some
    ///     <c>TReturn</c>.
    /// </typeparam>
    /// <returns>The same <see cref="IFlowlyBuilder" /> for further configuration.</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the call queue or the reply queue of <typeparamref name="TMessage" /> has the name of a message stream registered on the same provider in this service (by
    ///     <c>AddMessageRecorder</c> or <c>AddMessageStreamHandler</c>, in either order, including through
    ///     <see cref="QueueNameAttribute" />): a stream and a queue cannot share a name on one provider. The message names both
    ///     registrations and the provider. Also thrown when the reply queue of <typeparamref name="TMessage" /> has the name of
    ///     a queue on the same provider that is not a call reply queue (for example a handler queue named through
    ///     <see cref="QueueNameAttribute" />), whichever is registered first; the message names the queue and the provider.
    /// </exception>
    public static IFlowlyBuilder AddCallSubmitter<TMessage>(
        this IFlowlyBuilder flowlyBuilder,
        Action<CallSubmitterOptions>? configure = null)
        where TMessage : class
    {
        using var serviceProvider = flowlyBuilder.Services.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<FlowlyOptions>();

        if (string.IsNullOrWhiteSpace(options.InstanceName))
            throw new InvalidOperationException(
                $"FlowlyOptions.InstanceName must be set before registering a call submitter for '{typeof(TMessage).Name}'. " +
                "Override InstanceName on the configuration class (public override string? InstanceName => \"my-service\";), " +
                "which AddFlowly<T> and the Aspire AppHost both read. For an inline AddFlowly(options, configure) there is no class, so set options.InstanceName instead.");

        var submitterOptions = new CallSubmitterOptions();
        configure?.Invoke(submitterOptions);
        var timeout = submitterOptions.Timeout ?? options.MessageCallTimeout;

        var returnType = GetReturnType(typeof(TMessage));
        var callQueueName = flowlyBuilder.TopologyNameResolver.ResolveQueueName<TMessage>();
        var returnQueueName = flowlyBuilder.TopologyNameResolver.ResolveReplyQueueName(callQueueName, options.InstanceName);
        var providerName = ProviderNameResolver.Resolve<IMessageBusClient>(flowlyBuilder.Services, typeof(TMessage));

        var queueAndStreamNames = QueueAndStreamNameRegistry.GetOrCreate(flowlyBuilder.Services);
        queueAndStreamNames.AddQueue(providerName, callQueueName, $"AddCallSubmitter<{typeof(TMessage).Name}>()");
        queueAndStreamNames.AddQueue(providerName, returnQueueName, $"AddCallSubmitter<{typeof(TMessage).Name}>() (reply queue)");

        var queueRegistrar = serviceProvider.GetRequiredService<IQueueRegistrar>();
        queueRegistrar.Register(
            flowlyBuilder.Services,
            new DeferredQueueRegistration(returnQueueName, IsReplyQueue: true),
            providerName);
        queueRegistrar.Register(
            flowlyBuilder.Services,
            new DeferredQueueRegistration(callQueueName),
            providerName);

        var registerReturnQueueMethod = typeof(CallHandlerRegistrationExtensions)
            .GetMethod(nameof(RegisterReturnQueueInfrastructure), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(returnType);

        registerReturnQueueMethod.Invoke(null, [flowlyBuilder.Services, returnQueueName, providerName]);

        var registerSubmitterMethod = typeof(CallHandlerRegistrationExtensions)
            .GetMethod(nameof(RegisterCallSubmitter), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typeof(TMessage), returnType);

        registerSubmitterMethod.Invoke(null, [flowlyBuilder.Services, callQueueName, returnQueueName, providerName, timeout]);

        flowlyBuilder.Services.TryAddSingleton<IMessageCaller, MessageCaller>();

        FlowlySubmitterManifest.GetOrCreate(flowlyBuilder.Services)
            .Add(new DeferredSubmitterRegistration(typeof(TMessage), callQueueName, SubmitterKind.Call));

        return flowlyBuilder;
    }

    private static void RegisterCallHandler<TMessage, THandler, TReturn>(IFlowlyBuilder flowlyBuilder)
        where TMessage : class, IReturns<TReturn>
        where THandler : CallHandler<TMessage, TReturn>
        where TReturn : class
    {
        flowlyBuilder.Services.AddScoped<CallHandler<TMessage, TReturn>, THandler>();
        flowlyBuilder.AddMessageProcessor<TMessage, THandler,
            MessageProcessingBackgroundService<TMessage>,
            CallMessageHandlingStrategy<TMessage, TReturn>>();
    }

    private static void RegisterReturnQueueInfrastructure<TReturn>(
        IServiceCollection services,
        string returnQueueName,
        string providerName)
        where TReturn : class
    {
        services.TryAddSingleton<IPendingCallRegistry<TReturn>, PendingCallRegistry<TReturn>>();

        if (IsReturnQueueRegistered<TReturn>(services, returnQueueName, providerName))
            return;

        var settings = new CallReturnQueueSettings<TReturn>(returnQueueName, providerName);
        services.AddSingleton(settings);
        services.AddSingleton<IHostedService>(serviceProvider => new CallReturnQueueBackgroundService<TReturn>(
            serviceProvider.GetRequiredService<IMessageBusClientRegistry>(),
            settings,
            serviceProvider.GetRequiredService<IPendingCallRegistry<TReturn>>(),
            serviceProvider.GetRequiredService<ICallerInstrumentation>(),
            serviceProvider.GetRequiredService<ILogger<CallReturnQueueBackgroundService<TReturn>>>()));
    }

    private static bool IsReturnQueueRegistered<TReturn>(IServiceCollection services, string returnQueueName, string providerName)
        where TReturn : class
        => services
            .Where(service => service.ServiceType == typeof(CallReturnQueueSettings<TReturn>))
            .Select(service => service.ImplementationInstance)
            .OfType<CallReturnQueueSettings<TReturn>>()
            .Any(settings =>
                string.Equals(settings.ReturnQueueName, returnQueueName, StringComparison.Ordinal) &&
                string.Equals(settings.ProviderName, providerName, StringComparison.OrdinalIgnoreCase));

    private static void RegisterCallSubmitter<TMessage, TReturn>(
        IServiceCollection services,
        string callQueueName,
        string returnQueueName,
        string providerName,
        TimeSpan timeout)
        where TMessage : class, IReturns<TReturn>
        where TReturn : class
    {
        services.AddSingleton<ICallSubmitter<TMessage, TReturn>>(serviceProvider => new CallSubmitter<TMessage, TReturn>(
            serviceProvider.GetRequiredService<IMessageBusClientRegistry>(),
            callQueueName,
            returnQueueName,
            providerName,
            timeout,
            serviceProvider.GetRequiredService<IPendingCallRegistry<TReturn>>(),
            serviceProvider.GetRequiredService<ICallerInstrumentation>(),
            serviceProvider.GetRequiredService<ISendStepRunner>()));
    }

    private static Type GetReturnType(Type messageType)
    {
        var iReturns = messageType.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReturns<>));

        if (iReturns == null)
            throw new InvalidOperationException(
                $"Message type '{messageType.Name}' does not implement IReturns<TReturn>. " +
                "Call messages must implement IReturns<TReturn> to declare their response type.");

        return iReturns.GetGenericArguments()[0];
    }
}
