namespace Flowly.AzureServiceBus.Aspire.Tests;

public class TestServiceConfiguration : FlowlyDesignTimeFactory, IFlowlyConfiguration
{
    public const string EdgeCasesProviderName = "edge-cases";
    public const string LongQueueName = "extremely-long-service-bus-queue-name-that-exceeds-the-sixty-four-character-aspire-limit";

    public override string? InstanceName => "caller";

    public void Configure(IFlowlyBuilder builder)
    {
        builder
            .UseAzureServiceBus()
            .UseAzureServiceBus("AzureServiceBusEdgeCases", name: EdgeCasesProviderName)
            .AddMessageHandler<LongLivedMessage, LongLivedHandler>()
            .AddMessageHandler<DefaultLivedMessage, DefaultLivedHandler>()
            .AddMessageHandler<ShortLivedMessage, ShortLivedHandler>()
            .AddCallSubmitter<PingCallMessage>()
            .AddEventHandler<ParcelShippedEvent, ParcelShippedHandler>()
            .AddMessageHandler<DottedOrderCreatedMessage, DottedOrderCreatedHandler>()
            .AddMessageHandler<CollidingEntityMessage, CollidingEntityHandler>()
            .AddMessageHandler<OverlongQueueMessage, OverlongQueueHandler>()
            .AddEventSubmitter<InvoiceIssuedEvent>()
            .AddEventSubmitter<CollidingEntityEvent>()
            .AddEventHandler<OrderPlacedEvent, OrderSubscriptions.BillingHandler>()
            .AddEventHandler<PaymentReceivedEvent, PaymentSubscriptions.BillingHandler>()
            .AddEventHandler<UnderscoredTopicEvent, Billing_NotifyHandler>();
    }

    public record LongLivedMessage;

    public record DefaultLivedMessage;

    public record ShortLivedMessage;

    public record PingCallMessage : IReturns<PingCallReply>;

    public record PingCallReply;

    public record ParcelShippedEvent;

    [ProviderAffinity(EdgeCasesProviderName)]
    [QueueName("orders.created")]
    public record DottedOrderCreatedMessage;

    [ProviderAffinity(EdgeCasesProviderName)]
    [QueueName("shared-entity")]
    public record CollidingEntityMessage;

    [ProviderAffinity(EdgeCasesProviderName)]
    [QueueName(LongQueueName)]
    public record OverlongQueueMessage;

    [ProviderAffinity(EdgeCasesProviderName)]
    public record InvoiceIssuedEvent;

    [ProviderAffinity(EdgeCasesProviderName)]
    [EventName("shared-entity")]
    public record CollidingEntityEvent;

    [ProviderAffinity(EdgeCasesProviderName)]
    public record OrderPlacedEvent;

    [ProviderAffinity(EdgeCasesProviderName)]
    public record PaymentReceivedEvent;

    [ProviderAffinity(EdgeCasesProviderName)]
    [EventName("events.order_placed")]
    public record UnderscoredTopicEvent;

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

    public class DottedOrderCreatedHandler : MessageHandler<DottedOrderCreatedMessage>
    {
        public override Task Handle(IMessageContext<DottedOrderCreatedMessage> messageContext) => Task.CompletedTask;
    }

    public class CollidingEntityHandler : MessageHandler<CollidingEntityMessage>
    {
        public override Task Handle(IMessageContext<CollidingEntityMessage> messageContext) => Task.CompletedTask;
    }

    public class OverlongQueueHandler : MessageHandler<OverlongQueueMessage>
    {
        public override Task Handle(IMessageContext<OverlongQueueMessage> messageContext) => Task.CompletedTask;
    }

    public static class OrderSubscriptions
    {
        public class BillingHandler : EventHandlerBase<OrderPlacedEvent>
        {
            public override Task Handle(IEventContext<OrderPlacedEvent> eventContext, CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }

    public static class PaymentSubscriptions
    {
        public class BillingHandler : EventHandlerBase<PaymentReceivedEvent>
        {
            public override Task Handle(IEventContext<PaymentReceivedEvent> eventContext, CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }

    public class Billing_NotifyHandler : EventHandlerBase<UnderscoredTopicEvent>
    {
        public override Task Handle(IEventContext<UnderscoredTopicEvent> eventContext, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
