using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.MessageHandlingStrategies;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly;

/// <summary>
///     Provides extension methods for registering message handlers in the Flowly framework.
/// </summary>
public static class MessageHandlerRegistrationExtensions
{
    /// <summary>
    ///     Registers a message handler for the specified message type.
    /// </summary>
    /// <param name="flowlyBuilder">A valid IFlowlyBuilder instance</param>
    /// <typeparam name="TMessage">The type of the message to handle</typeparam>
    /// <typeparam name="THandler">The type of the message handler</typeparam>
    /// <returns>A IMessageHandlerBuilder instance for further configuration</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the queue of <typeparamref name="TMessage" /> has the name of a message stream registered on the same provider in this service (by
    ///     <c>AddMessageRecorder</c> or <c>AddMessageStreamHandler</c>, in either order, including through
    ///     <see cref="QueueNameAttribute" />): a stream and a queue cannot share a name on one provider. The message names both
    ///     registrations and the provider.
    /// </exception>
    public static IMessageHandlerBuilder<TMessage> AddMessageHandler<TMessage, THandler>(this IFlowlyBuilder flowlyBuilder)
        where THandler : MessageHandler<TMessage>
        where TMessage : class
    {
        flowlyBuilder.Services.AddScoped<MessageHandler<TMessage>, THandler>();
        flowlyBuilder.AddMessageProcessor<TMessage, THandler, MessageProcessingBackgroundService<TMessage>, StandardMessageHandlingStrategy<TMessage>>();

        return new MessageHandlerBuilder<TMessage>(flowlyBuilder);
    }

    /// <summary>
    ///     Registers a batch message handler for the specified message type.
    /// </summary>
    /// <param name="flowlyBuilder">A valid IFlowlyBuilder instance</param>
    /// <typeparam name="TMessage">The type of the message to handle</typeparam>
    /// <typeparam name="THandler">The type of the batch message handler</typeparam>
    /// <returns>A IMessageHandlerBuilder instance for further configuration</returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the queue of <typeparamref name="TMessage" /> has the name of a message stream registered on the same provider in this service (by
    ///     <c>AddMessageRecorder</c> or <c>AddMessageStreamHandler</c>, in either order, including through
    ///     <see cref="QueueNameAttribute" />): a stream and a queue cannot share a name on one provider. The message names both
    ///     registrations and the provider.
    /// </exception>
    public static IFlowlyBuilder AddBatchMessageHandler<TMessage, THandler>(this IFlowlyBuilder flowlyBuilder)
        where THandler : BatchMessageHandler<TMessage>
        where TMessage : class
    {
        flowlyBuilder.Services.AddScoped<BatchMessageHandler<TMessage>, THandler>();
        flowlyBuilder.AddMessageProcessor<TMessage, THandler, BatchProcessingBackgroundService<TMessage>>();

        return flowlyBuilder;
    }
}