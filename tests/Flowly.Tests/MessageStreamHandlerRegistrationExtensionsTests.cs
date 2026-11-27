using Flowly.MessageInfrastructure.StreamPartitions;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.Tests;

public class MessageStreamHandlerRegistrationExtensionsTests
{
    private static IFlowlyBuilder CreateBuilder(string providerName, bool streamCapable = true)
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, streamCapable ? new StreamCapableStubClient() : new StubMessageBusClient(), null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new ProviderQueueManifest(providerName, true, "Stub"));

        return new StubFlowlyBuilder(services);
    }

    private static IFlowlyBuilder CreateInMemoryBuilder(string providerName)
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, new InMemoryStubClient(), null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new ProviderQueueManifest(providerName, true, "in-memory"));

        return new StubFlowlyBuilder(services);
    }

    private static IFlowlyBuilder CreatePartitionedBuilder(string providerName, bool partitionedCapable = true)
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, partitionedCapable ? new PartitionedStreamCapableStubClient() : new StreamCapableStubClient(), null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new ProviderQueueManifest(providerName, true, "Stub"));

        return new StubFlowlyBuilder(services);
    }

    private static IFlowlyBuilder CreateStreamOnlyBuilder(string providerName)
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, new FakeStreamOnlyClient(), null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new ProviderQueueManifest(providerName, true, "Stub"));

        return new StubFlowlyBuilder(services);
    }

    public class AddMessageStreamHandler
    {
        [Fact]
        public void WithStreamOnlyProvider_RegistersHandlerSettings()
        {
            var flowlyBuilder = CreateStreamOnlyBuilder("streams");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            Assert.Contains(
                flowlyBuilder.Services,
                s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>));
        }

        [Fact]
        public void RegistersTheStreamPartitionStateRegistry()
        {
            var flowlyBuilder = CreateBuilder("streams");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            Assert.Single(flowlyBuilder.Services, descriptor => descriptor.ServiceType == typeof(IStreamPartitionStateRegistry));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WithQueueOnlyAndStreamOnlyProvidersInEitherOrder_RoutesStreamToStreamOnlyProvider(bool queueProviderFirst)
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            var streamsManifest = new ProviderQueueManifest("streams", false, "Stub");
            var queuesManifest = new ProviderQueueManifest("queues", true, "Stub");
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            services.AddSingleton(streamsManifest);
            services.AddSingleton(queuesManifest);
            var providers = new (string Name, ITransportClient Client)[] { ("queues", new StubMessageBusClient()), ("streams", new FakeStreamOnlyClient()) };

            foreach (var provider in queueProviderFirst ? providers : providers.Reverse())
            {
                registry.Register(provider.Name, provider.Client, null);
            }

            new StubFlowlyBuilder(services).AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var settings = services
                .Where(s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>))
                .Select(s => (MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>)s.ImplementationInstance!)
                .Single();
            Assert.Equal("streams", settings.ProviderName);
            Assert.Empty(queuesManifest.Queues);
            Assert.Single(streamsManifest.Queues);
        }

        [Fact]
        public void WithAffinityToQueueOnlyProvider_ThrowsNamingContractCapabilityAndRegisteredProviders()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("streams", new FakeStreamOnlyClient(), null);
            registry.Register("queues", new StubMessageBusClient(), null);
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            var flowlyBuilder = new StubFlowlyBuilder(services);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                flowlyBuilder.AddMessageStreamHandler<QueuesPinnedReading, QueuesPinnedReadingHandler>());

            Assert.Contains(nameof(QueuesPinnedReading), exception.Message);
            Assert.Contains("'queues' does not support message streaming", exception.Message);
            Assert.Contains("streams (message streaming)", exception.Message);
            Assert.Contains("queues (queue-based messaging)", exception.Message);
        }

        [Fact]
        public void RegistersHandlerAsScoped()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var descriptor = flowlyBuilder.Services.Single(s => s.ServiceType == typeof(TelemetryReadingHandler));
            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
            Assert.Equal(typeof(TelemetryReadingHandler), descriptor.ImplementationType);
        }

        [Fact]
        public void RegistersHandlerSettingsSingleton()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var handlerSettings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>))
                .Select(s => (MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>)s.ImplementationInstance!)
                .Single();

            Assert.Equal("telemetry-reading", handlerSettings.QueueName);
            Assert.Equal("primary", handlerSettings.ProviderName);
            Assert.Equal(nameof(TelemetryReadingHandler), handlerSettings.HandlerName);
            Assert.Equal(StartPosition.First(), handlerSettings.StartPosition);
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public void WithProviderAffinity_MatchesTheRegisteredProviderNameIgnoringCase(string registeredProviderName)
        {
            var flowlyBuilder = CreateBuilder(registeredProviderName);

            flowlyBuilder.AddMessageStreamHandler<SecondaryReading, SecondaryReadingHandler>();

            var handlerSettings = flowlyBuilder.Services
                .Select(s => s.ImplementationInstance)
                .OfType<MessageStreamHandlerSettings<SecondaryReading, SecondaryReadingHandler>>()
                .Single();

            Assert.Equal(registeredProviderName, handlerSettings.ProviderName);
            Assert.Contains(flowlyBuilder.Services.Select(s => s.ImplementationInstance).OfType<ProviderQueueManifest>().Single().Queues, q => q.QueueName == "secondary-reading");
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public void WithProviderAffinityOnPartitionedStream_MatchesTheRegisteredProviderNameIgnoringCase(string registeredProviderName)
        {
            var flowlyBuilder = CreatePartitionedBuilder(registeredProviderName);

            flowlyBuilder.AddMessageStreamHandler<SecondaryPartitionedReading, SecondaryPartitionedReadingHandler>();

            var handlerSettings = flowlyBuilder.Services
                .Select(s => s.ImplementationInstance)
                .OfType<PartitionedMessageStreamHandlerSettings<SecondaryPartitionedReading, SecondaryPartitionedReadingHandler>>()
                .Single();

            Assert.Equal(registeredProviderName, handlerSettings.ProviderName);
            Assert.Contains(flowlyBuilder.Services.Select(s => s.ImplementationInstance).OfType<ProviderQueueManifest>().Single().Queues, q => q.QueueName == "secondary-partitioned-reading");
        }

        [Fact]
        public void AfterMessageHandlerForTheSameType_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageHandler<Order, OrderHandler>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddMessageStreamHandler<Order, OrderStreamHandler>());

            Assert.Contains("'order' on provider 'primary'", exception.Message);
            Assert.Contains("as a message stream by AddMessageStreamHandler<Order, OrderStreamHandler>()", exception.Message);
            Assert.Contains("as a queue by handler OrderHandler for Order", exception.Message);
        }

        [Fact]
        public void AfterCallSubmitterForTheSameType_Throws()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddCallSubmitter<Quote>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddMessageStreamHandler<Quote, QuoteStreamHandler>());

            Assert.Contains("as a queue by AddCallSubmitter<Quote>()", exception.Message);
        }

        [Fact]
        public void AfterMessageSubmitterForTheSameType_Throws()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageSubmitter<Order>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddMessageStreamHandler<Order, OrderStreamHandler>());

            Assert.Contains("as a queue by AddMessageSubmitter<Order>()", exception.Message);
        }

        [Fact]
        public void OnAPartitionedStreamAfterMessageHandlerWithTheSameQueueName_Throws()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageHandler<Order, OrderHandler>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddMessageStreamHandler<PartitionedOrder, PartitionedOrderStreamHandler>());

            Assert.Contains("as a message stream by AddMessageStreamHandler<PartitionedOrder, PartitionedOrderStreamHandler>()", exception.Message);
            Assert.Contains("as a queue by handler OrderHandler for Order", exception.Message);
        }

        [Fact]
        public void AfterMessageRecorderForTheSameType_DoesNotThrow()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageRecorder<Order>();

            flowlyBuilder.AddMessageStreamHandler<Order, OrderStreamHandler>();

            Assert.Contains(flowlyBuilder.Services, s => s.ServiceType == typeof(MessageStreamHandlerSettings<Order, OrderStreamHandler>));
        }

        [Fact]
        public void RegistersStreamProcessingBackgroundService()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var descriptor = flowlyBuilder.Services.FirstOrDefault(s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(MessageStreamProcessingBackgroundService<TelemetryReading, TelemetryReadingHandler>));

            Assert.NotNull(descriptor);
        }

        [Fact]
        public void WhenClientIsNotStreamCapable_Throws()
        {
            var flowlyBuilder = CreateBuilder("primary", streamCapable: false);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>());

            Assert.Contains("primary", exception.Message);
            Assert.Contains(nameof(IStreamCapableMessageBusClient), exception.Message);
        }

        [Fact]
        public void WhenHandlerDoesNotSetStartPosition_Throws()
        {
            var flowlyBuilder = CreateBuilder("primary");

            var exception = Assert.Throws<InvalidOperationException>(() =>
                flowlyBuilder.AddMessageStreamHandler<TelemetryReading, HandlerWithoutStartPosition>());

            Assert.Contains("StartPosition", exception.Message);
        }

        [Fact]
        public void MarksQueueAsStreamWithRetentionFromContract()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<RetainedReading, RetainedReadingHandler>();

            var streamQueueManifest = StreamQueueManifest.GetOrCreate(flowlyBuilder.Services);
            Assert.True(streamQueueManifest.TryGetRetention("retained-reading", out var retention));
            Assert.Equal(3600, retention.MaxAgeSeconds);
        }

        [Fact]
        public void RegistersQueueInProviderManifest()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var providerManifest = flowlyBuilder.Services
                .Where(s => s.ImplementationInstance is ProviderQueueManifest)
                .Select(s => (ProviderQueueManifest)s.ImplementationInstance!)
                .Single();

            Assert.Contains(providerManifest.Queues, q => q.QueueName == "telemetry-reading");
        }

        [Fact]
        public void ReturnsTheBuilder_ForFluentChaining()
        {
            var flowlyBuilder = CreateBuilder("primary");

            var returned = flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            Assert.Same(flowlyBuilder, returned);
        }

        [Fact]
        public void WhenTwoHandlersRegisteredForSameMessageType_EachGetsIndependentRegistrations()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();
            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandlerTwo>();

            Assert.Single(flowlyBuilder.Services, s => s.ServiceType == typeof(TelemetryReadingHandler));
            Assert.Single(flowlyBuilder.Services, s => s.ServiceType == typeof(TelemetryReadingHandlerTwo));

            var settingsOne = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>))
                .Select(s => (MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>)s.ImplementationInstance!)
                .Single();

            var settingsTwo = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandlerTwo>))
                .Select(s => (MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandlerTwo>)s.ImplementationInstance!)
                .Single();

            Assert.Equal(nameof(TelemetryReadingHandler), settingsOne.HandlerName);
            Assert.Equal(nameof(TelemetryReadingHandlerTwo), settingsTwo.HandlerName);

            Assert.Contains(flowlyBuilder.Services, s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(MessageStreamProcessingBackgroundService<TelemetryReading, TelemetryReadingHandler>));

            Assert.Contains(flowlyBuilder.Services, s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(MessageStreamProcessingBackgroundService<TelemetryReading, TelemetryReadingHandlerTwo>));
        }

        [Fact]
        public void WhenSameHandlerTypeRegisteredTwice_Throws()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var exception = Assert.Throws<InvalidOperationException>(() =>
                flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>());

            Assert.Contains(nameof(TelemetryReadingHandler), exception.Message);
        }

        [Fact]
        public void ConsumerNameDefaultsToHandlerTypeName()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            var handlerSettings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>))
                .Select(s => (MessageStreamHandlerSettings<TelemetryReading, TelemetryReadingHandler>)s.ImplementationInstance!)
                .Single();

            Assert.Equal(nameof(TelemetryReadingHandler), handlerSettings.ConsumerName);
        }

        [Fact]
        public void ConsumerNameCanBeOverriddenInConfigure()
        {
            var flowlyBuilder = CreateBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<TelemetryReading, HandlerWithCustomConsumerName>();

            var handlerSettings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(MessageStreamHandlerSettings<TelemetryReading, HandlerWithCustomConsumerName>))
                .Select(s => (MessageStreamHandlerSettings<TelemetryReading, HandlerWithCustomConsumerName>)s.ImplementationInstance!)
                .Single();

            Assert.Equal("custom-consumer", handlerSettings.ConsumerName);
        }

        [Fact]
        public void WhenCheckpointRegisteredAgainstInMemoryProvider_Throws()
        {
            var flowlyBuilder = CreateInMemoryBuilder("primary");
            flowlyBuilder.Services.AddSingleton<MessageStreamCheckpoint<TelemetryReading>>(new FakeCheckpoint());

            var exception = Assert.Throws<InvalidOperationException>(() =>
                flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>());

            Assert.Contains(nameof(MessageStreamCheckpoint<TelemetryReading>), exception.Message);
        }

        [Fact]
        public void WhenNoCheckpointRegisteredAgainstInMemoryProvider_DoesNotThrow()
        {
            var flowlyBuilder = CreateInMemoryBuilder("primary");

            var returned = flowlyBuilder.AddMessageStreamHandler<TelemetryReading, TelemetryReadingHandler>();

            Assert.Same(flowlyBuilder, returned);
        }

        [Fact]
        public void WhenMessageContractHasStreamPartitions_RegistersPartitionedBackgroundService()
        {
            var flowlyBuilder = CreatePartitionedBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<PartitionedReading, PartitionedReadingHandler>();

            Assert.Contains(flowlyBuilder.Services, s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(PartitionedMessageStreamProcessingBackgroundService<PartitionedReading, PartitionedReadingHandler>));

            Assert.DoesNotContain(flowlyBuilder.Services, s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(MessageStreamProcessingBackgroundService<PartitionedReading, PartitionedReadingHandler>));
        }

        [Fact]
        public void WhenMessageContractHasStreamPartitions_RegistersPartitionedSettingsWithPartitionCount()
        {
            var flowlyBuilder = CreatePartitionedBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<PartitionedReading, PartitionedReadingHandler>();

            var settings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(PartitionedMessageStreamHandlerSettings<PartitionedReading, PartitionedReadingHandler>))
                .Select(s => (PartitionedMessageStreamHandlerSettings<PartitionedReading, PartitionedReadingHandler>)s.ImplementationInstance!)
                .Single();

            Assert.Equal(4, settings.PartitionCount);
            Assert.Equal("partitioned-reading", settings.QueueName);
        }

        [Fact]
        public void MarksQueueAsStreamWithPartitionCountFromContract()
        {
            var flowlyBuilder = CreatePartitionedBuilder("primary");

            flowlyBuilder.AddMessageStreamHandler<PartitionedReading, PartitionedReadingHandler>();

            var streamQueueManifest = StreamQueueManifest.GetOrCreate(flowlyBuilder.Services);
            Assert.Equal(4, streamQueueManifest.GetPartitionCount("partitioned-reading"));
        }

        [Fact]
        public void WhenStreamPartitionsButClientNotPartitionedCapable_Throws()
        {
            var flowlyBuilder = CreatePartitionedBuilder("primary", partitionedCapable: false);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                flowlyBuilder.AddMessageStreamHandler<PartitionedReading, PartitionedReadingHandler>());

            Assert.Contains(nameof(IPartitionedStreamCapableMessageBusClient), exception.Message);
        }
    }

    private sealed class FakeCheckpoint : MessageStreamCheckpoint<TelemetryReading>
    {
        protected internal override Task InitializeCheckpoint(MessageStreamCheckpointContext context, CancellationToken cancellationToken)
            => Task.CompletedTask;

        protected internal override Task<long?> GetStreamPosition(MessageStreamCheckpointContext context, CancellationToken cancellationToken)
            => Task.FromResult<long?>(null);

        protected internal override Task SaveStreamPosition(MessageStreamCheckpointSaveContext context, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class InMemoryStubClient : IMessageBusClient, IStreamCapableMessageBusClient
    {
        public string MessagingSystem => "in-memory";

        public Task<IMessageBusProcessor<TMessage>> CreateStreamProcessor<TMessage>(string queueName, StartPosition startPosition, MessageBusProcessorOptions options)
            => throw new NotImplementedException();

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotImplementedException();

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private record TelemetryReading;

    [StreamRetention(maxAgeSeconds: 3600)]
    private record RetainedReading;

    private class TelemetryReadingHandler : MessageStreamHandler<TelemetryReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<TelemetryReading> messageContext) => Task.CompletedTask;
    }

    [ProviderAffinity("queues")]
    private record QueuesPinnedReading;

    [ProviderAffinity("Secondary")]
    private record SecondaryReading;

    private class SecondaryReadingHandler : MessageStreamHandler<SecondaryReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<SecondaryReading> messageContext) => Task.CompletedTask;
    }

    [ProviderAffinity("Secondary")]
    [StreamPartitions(4)]
    private record SecondaryPartitionedReading;

    private class SecondaryPartitionedReadingHandler : MessageStreamHandler<SecondaryPartitionedReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<SecondaryPartitionedReading> messageContext) => Task.CompletedTask;
    }

    private class QueuesPinnedReadingHandler : MessageStreamHandler<QueuesPinnedReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<QueuesPinnedReading> messageContext) => Task.CompletedTask;
    }

    private class TelemetryReadingHandlerTwo : MessageStreamHandler<TelemetryReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.Last();

        public override Task Handle(IMessageStreamContext<TelemetryReading> messageContext) => Task.CompletedTask;
    }

    private class HandlerWithCustomConsumerName : MessageStreamHandler<TelemetryReading>
    {
        public override void Configure(MessageStreamHandlerOptions options)
        {
            options.StartPosition = StartPosition.First();
            options.ConsumerName = "custom-consumer";
        }

        public override Task Handle(IMessageStreamContext<TelemetryReading> messageContext) => Task.CompletedTask;
    }

    private class HandlerWithoutStartPosition : MessageStreamHandler<TelemetryReading>
    {
        public override Task Handle(IMessageStreamContext<TelemetryReading> messageContext) => Task.CompletedTask;
    }

    private class RetainedReadingHandler : MessageStreamHandler<RetainedReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<RetainedReading> messageContext) => Task.CompletedTask;
    }

    private class StubMessageBusClient : IMessageBusClient
    {
        public string MessagingSystem => "Stub";

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotImplementedException();

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private class StreamCapableStubClient : StubMessageBusClient, IStreamCapableMessageBusClient
    {
        public Task<IMessageBusProcessor<TMessage>> CreateStreamProcessor<TMessage>(string queueName, StartPosition startPosition, MessageBusProcessorOptions options)
            => throw new NotImplementedException();
    }

    [StreamPartitions(4)]
    private record PartitionedReading;

    private class PartitionedReadingHandler : MessageStreamHandler<PartitionedReading>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<PartitionedReading> messageContext) => Task.CompletedTask;
    }

    private sealed class PartitionedStreamCapableStubClient : StreamCapableStubClient, IPartitionedStreamCapableMessageBusClient
    {
        public Task<IPartitionedStreamConsumer<TMessage>> CreatePartitionedStreamConsumer<TMessage>(
            string queueName, int partitionCount, Func<int, CancellationToken, Task<StartPosition>> resolveStartPosition, MessageBusProcessorOptions options,
            ILogger logger)
            => throw new NotImplementedException();
    }

    private record Order;

    private class OrderHandler : MessageHandler<Order>
    {
        public override Task Handle(IMessageContext<Order> messageContext) => Task.CompletedTask;
    }

    private class OrderStreamHandler : MessageStreamHandler<Order>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<Order> messageContext) => Task.CompletedTask;
    }

    [QueueName("order")]
    [StreamPartitions(2)]
    private record PartitionedOrder;

    private class PartitionedOrderStreamHandler : MessageStreamHandler<PartitionedOrder>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<PartitionedOrder> messageContext) => Task.CompletedTask;
    }

    private record Quote(string Symbol) : IReturns<QuoteResult>;

    private record QuoteResult(decimal Price);

    private class QuoteStreamHandler : MessageStreamHandler<Quote>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<Quote> messageContext) => Task.CompletedTask;
    }
}
