namespace Flowly.AzureServiceBus.Aspire.Tests;

public class TestServiceConfiguration : FlowlyDesignTimeFactory, IFlowlyConfiguration
{
    public void Configure(IFlowlyBuilder builder)
    {
        builder
            .UseAzureServiceBus()
            .AddMessageHandler<LongLivedMessage, LongLivedHandler>()
            .AddMessageHandler<DefaultLivedMessage, DefaultLivedHandler>()
            .AddMessageHandler<ShortLivedMessage, ShortLivedHandler>()
            .AddEventHandler<ParcelShippedEvent, ParcelShippedHandler>();
    }

    public record LongLivedMessage;

    public record DefaultLivedMessage;

    public record ShortLivedMessage;

    public record ParcelShippedEvent;

    [DefaultMessageTimeToLive("3.00:00:00")]
    public class LongLivedHandler : MessageHandler<LongLivedMessage>
    {
        public override Task Handle(IMessageContext<LongLivedMessage> messageContext) => Task.CompletedTask;
    }

    public class DefaultLivedHandler : MessageHandler<DefaultLivedMessage>
    {
        public override Task Handle(IMessageContext<DefaultLivedMessage> messageContext) => Task.CompletedTask;
    }

    [DefaultMessageTimeToLive("00:10:00")]
    public class ShortLivedHandler : MessageHandler<ShortLivedMessage>
    {
        public override Task Handle(IMessageContext<ShortLivedMessage> messageContext) => Task.CompletedTask;
    }

    public class ParcelShippedHandler : EventHandlerBase<ParcelShippedEvent>
    {
        public override Task Handle(IEventContext<ParcelShippedEvent> eventContext, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
