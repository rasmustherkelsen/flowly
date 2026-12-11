using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Callers;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Registration;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flowly.Tests;

public class CallHandlerRegistrationExtensionsTests
{
    public class AddCallSubmitter
    {
        [Fact]
        public void WithStreamOnlyProvider_ThrowsDescriptiveError()
        {
            var (flowlyBuilder, _) = CreateBuilder("streams", instanceName: "sender", client: new FakeStreamOnlyClient());

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddCallSubmitter<PingMessage>());

            Assert.Contains("requires a provider that supports queue-based messaging", exception.Message);
            Assert.Contains("streams (message streaming)", exception.Message);
        }

        [Fact]
        public void WithoutInstanceName_Throws()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: null);

            var exception = Assert.Throws<InvalidOperationException>(
                () => flowlyBuilder.AddCallSubmitter<PingMessage>());

            Assert.Contains("InstanceName", exception.Message);
            Assert.Contains("Override InstanceName on the configuration class", exception.Message);
            Assert.Contains("inline AddFlowly", exception.Message);
        }

        [Fact]
        public void WithInstanceName_RegistersIMessageCaller()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender");

            flowlyBuilder.AddCallSubmitter<PingMessage>();

            Assert.Contains(flowlyBuilder.Services, s => s.ServiceType == typeof(IMessageCaller));
        }

        [Fact]
        public async Task WithInstanceName_RegistersCallReturnQueueBackgroundService()
        {
            var primaryClient = new RecordingMessageBusClient();
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", client: primaryClient);

            flowlyBuilder.AddCallSubmitter<PingMessage>();
            await StartReturnQueueConsumers(flowlyBuilder);

            Assert.Equal([("ping-reply-sender", typeof(PongMessage))], primaryClient.ConsumedQueues);
        }

        [Fact]
        public async Task WithTwoMessagesSharingAReturnType_ConsumesBothReplyQueues()
        {
            var primaryClient = new RecordingMessageBusClient();
            var (flowlyBuilder, manifest) = CreateBuilder("primary", instanceName: "sender", client: primaryClient);

            flowlyBuilder.AddCallSubmitter<PingMessage>();
            flowlyBuilder.AddCallSubmitter<SlowPingMessage>();
            await StartReturnQueueConsumers(flowlyBuilder);

            Assert.Equal([("ping-reply-sender", typeof(PongMessage)), ("slow-ping-reply-sender", typeof(PongMessage))], primaryClient.ConsumedQueues);
            Assert.Equal(["ping", "ping-reply-sender", "slow-ping", "slow-ping-reply-sender"], manifest.Queues.Select(queue => queue.QueueName).Order());
        }

        [Fact]
        public async Task WithAnotherReturnTypeAmongThem_ConsumesEachReplyQueueWithItsOwnReturnType()
        {
            var primaryClient = new RecordingMessageBusClient();
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", client: primaryClient);

            flowlyBuilder.AddCallSubmitter<PingMessage>();
            flowlyBuilder.AddCallSubmitter<CountMessage>();
            flowlyBuilder.AddCallSubmitter<SlowPingMessage>();
            await StartReturnQueueConsumers(flowlyBuilder);

            Assert.Equal(
                [("ping-reply-sender", typeof(PongMessage)), ("count-reply-sender", typeof(CountReply)), ("slow-ping-reply-sender", typeof(PongMessage))],
                primaryClient.ConsumedQueues);
        }

        [Fact]
        public async Task WithMessagesOnDifferentProvidersSharingAReturnType_ConsumesEachReplyQueueOnItsProvider()
        {
            var primaryClient = new RecordingMessageBusClient();
            var secondaryClient = new RecordingMessageBusClient();
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", client: primaryClient);
            AddProvider(flowlyBuilder.Services, "secondary", secondaryClient);

            flowlyBuilder.AddCallSubmitter<PingMessage>();
            flowlyBuilder.AddCallSubmitter<SecondaryPingMessage>();
            await StartReturnQueueConsumers(flowlyBuilder);

            Assert.Equal([("ping-reply-sender", typeof(PongMessage))], primaryClient.ConsumedQueues);
            Assert.Equal([("secondary-ping-reply-sender", typeof(PongMessage))], secondaryClient.ConsumedQueues);
        }

        [Fact]
        public async Task WithTheSameQueueNameOnDifferentProviders_ConsumesTheReplyQueueOnBothProviders()
        {
            var primaryClient = new RecordingMessageBusClient();
            var secondaryClient = new RecordingMessageBusClient();
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", client: primaryClient);
            AddProvider(flowlyBuilder.Services, "secondary", secondaryClient);

            flowlyBuilder.AddCallSubmitter<PingMessage>();
            flowlyBuilder.AddCallSubmitter<SameQueueSecondaryPingMessage>();
            await StartReturnQueueConsumers(flowlyBuilder);

            Assert.Equal([("ping-reply-sender", typeof(PongMessage))], primaryClient.ConsumedQueues);
            Assert.Equal([("ping-reply-sender", typeof(PongMessage))], secondaryClient.ConsumedQueues);
        }

        [Fact]
        public async Task RegisteredTwice_ConsumesTheReplyQueueOnce()
        {
            var primaryClient = new RecordingMessageBusClient();
            var (flowlyBuilder, manifest) = CreateBuilder("primary", instanceName: "sender", client: primaryClient);

            flowlyBuilder.AddCallSubmitter<PingMessage>();
            flowlyBuilder.AddCallSubmitter<SlowPingMessage>();
            flowlyBuilder.AddCallSubmitter<PingMessage>();
            await StartReturnQueueConsumers(flowlyBuilder);

            Assert.Equal([("ping-reply-sender", typeof(PongMessage)), ("slow-ping-reply-sender", typeof(PongMessage))], primaryClient.ConsumedQueues);
            Assert.Equal(["ping", "ping-reply-sender", "slow-ping", "slow-ping-reply-sender"], manifest.Queues.Select(queue => queue.QueueName).Order());
        }

        [Fact]
        public async Task RegisteredTwice_UsesTheTimeoutOfTheLastRegistration()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", client: new FakeMessageBusClient(new FakeMessageBusSender()));

            flowlyBuilder.AddCallSubmitter<PingMessage>(opts => opts.Timeout = TimeSpan.FromMinutes(5));
            flowlyBuilder.AddCallSubmitter<PingMessage>(opts => opts.Timeout = TimeSpan.FromMilliseconds(50));

            await AssertCallTimesOutBeforeGuard(flowlyBuilder);
        }

        [Fact]
        public void WithInstanceName_RegistersReplyQueueInManifest()
        {
            var (flowlyBuilder, manifest) = CreateBuilder("primary", instanceName: "sender");

            flowlyBuilder.AddCallSubmitter<PingMessage>();

            Assert.Contains(manifest.Queues, q => q.QueueName == "ping-reply-sender" && q.IsReplyQueue);
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public void WithProviderAffinity_MatchesTheRegisteredProviderNameIgnoringCase(string registeredProviderName)
        {
            var (flowlyBuilder, manifest) = CreateBuilder(registeredProviderName, instanceName: "sender");

            flowlyBuilder.AddCallSubmitter<SecondaryPingMessage>();

            Assert.Contains(manifest.Queues, q => q.QueueName == "secondary-ping" && !q.IsReplyQueue);
            Assert.Contains(manifest.Queues, q => q.QueueName == "secondary-ping-reply-sender" && q.IsReplyQueue);
        }

        [Fact]
        public void AfterMessageRecorderForTheSameType_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageRecorder<PingMessage>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddCallSubmitter<PingMessage>());

            Assert.Contains("'ping' on provider 'primary'", exception.Message);
            Assert.Contains("as a message stream by AddMessageRecorder<PingMessage>()", exception.Message);
            Assert.Contains("as a queue by AddCallSubmitter<PingMessage>()", exception.Message);
        }

        [Fact]
        public void WithAReplyQueueNamedLikeAStream_Throws()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageRecorder<ReplyQueueNamedReading>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddCallSubmitter<PingMessage>());

            Assert.Contains("as a queue by AddCallSubmitter<PingMessage>() (reply queue)", exception.Message);
        }

        [Fact]
        public void WithInstanceName_RegistersCallQueueInManifest()
        {
            var (flowlyBuilder, manifest) = CreateBuilder("primary", instanceName: "sender");

            flowlyBuilder.AddCallSubmitter<PingMessage>();

            Assert.Contains(manifest.Queues, q => q.QueueName == "ping" && !q.IsReplyQueue);
        }

        [Fact]
        public async Task CustomTimeout_IsAppliedToCallSubmitter()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", globalTimeout: TimeSpan.FromMinutes(5), client: new FakeMessageBusClient(new FakeMessageBusSender()));

            flowlyBuilder.AddCallSubmitter<PingMessage>(opts => opts.Timeout = TimeSpan.FromMilliseconds(50));

            await AssertCallTimesOutBeforeGuard(flowlyBuilder);
        }

        [Fact]
        public async Task WithoutCustomTimeout_FallsBackToGlobalDefault()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", globalTimeout: TimeSpan.FromMilliseconds(50), client: new FakeMessageBusClient(new FakeMessageBusSender()));

            flowlyBuilder.AddCallSubmitter<PingMessage>();

            await AssertCallTimesOutBeforeGuard(flowlyBuilder);
        }

        [Fact]
        public async Task RegisteredSubmitterSendsToCallQueueWithReplyToQueue()
        {
            var sender = new FakeMessageBusSender();
            var client = new FakeMessageBusClient(sender);
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", globalTimeout: TimeSpan.FromMilliseconds(50), client: client);

            flowlyBuilder.AddCallSubmitter<PingMessage>();

            await AssertCallTimesOutBeforeGuard(flowlyBuilder);
            Assert.Equal("ping", client.CreatedSenderForQueue);
            Assert.Equal("ping-reply-sender", Assert.Single(sender.SentMessages).Properties.ReplyTo);
        }

        [Fact]
        public async Task RegisteredSubmitterRunsSendStepsFromTheContainer()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: "sender", client: new FakeMessageBusClient(new FakeMessageBusSender()));
            var sendStepRunner = new CountingSendStepRunner();
            flowlyBuilder.Services.AddSingleton<ISendStepRunner>(sendStepRunner);
            flowlyBuilder.Services.AddSingleton<ICallerInstrumentation, NullCallerInstrumentation>();
            flowlyBuilder.AddCallSubmitter<PingMessage>();
            using var serviceProvider = flowlyBuilder.Services.BuildServiceProvider();
            var callSubmitter = serviceProvider.GetRequiredService<ICallSubmitter<PingMessage, PongMessage>>();

            await Assert.ThrowsAsync<InvalidOperationException>(() => callSubmitter.Submit(new PingMessage("hi"), CancellationToken.None));

            Assert.Equal(1, sendStepRunner.Runs);
        }

        private static async Task StartReturnQueueConsumers(IFlowlyBuilder flowlyBuilder)
        {
            flowlyBuilder.Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            flowlyBuilder.Services.AddSingleton<ICallerInstrumentation, NullCallerInstrumentation>();
            await using var serviceProvider = flowlyBuilder.Services.BuildServiceProvider();

            foreach (var backgroundService in serviceProvider.GetServices<IHostedService>().Cast<BackgroundService>())
            {
                await backgroundService.StartAsync(CancellationToken.None);
                await backgroundService.ExecuteTask!;
            }
        }

        private static async Task AssertCallTimesOutBeforeGuard(IFlowlyBuilder flowlyBuilder)
        {
            flowlyBuilder.Services.AddSingleton<ICallerInstrumentation, NullCallerInstrumentation>();
            flowlyBuilder.Services.TryAddSingleton<ISendStepRunner>(SendStepRunner.None);
            using var serviceProvider = flowlyBuilder.Services.BuildServiceProvider();
            using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var callSubmitter = serviceProvider.GetRequiredService<ICallSubmitter<PingMessage, PongMessage>>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => callSubmitter.Submit(new PingMessage("hi"), guard.Token));

            Assert.False(guard.IsCancellationRequested);
        }
    }

    public class AddCallHandler
    {
        [Fact]
        public void RegistersCallHandlerAsScoped()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: null);

            flowlyBuilder.AddCallHandler<PingMessage, PingCallHandler>();

            Assert.Contains(flowlyBuilder.Services, s =>
                s.ServiceType == typeof(CallHandler<PingMessage, PongMessage>) &&
                s.ImplementationType == typeof(PingCallHandler) &&
                s.Lifetime == ServiceLifetime.Scoped);
        }

        [Fact]
        public void RegistersMessageHandlingBackgroundService()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: null);

            flowlyBuilder.AddCallHandler<PingMessage, PingCallHandler>();

            Assert.Contains(flowlyBuilder.Services, s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(MessageProcessingBackgroundService<PingMessage>));
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public void WithProviderAffinity_MatchesTheRegisteredProviderNameIgnoringCase(string registeredProviderName)
        {
            var (flowlyBuilder, manifest) = CreateBuilder(registeredProviderName, instanceName: null);

            flowlyBuilder.AddCallHandler<SecondaryPingMessage, SecondaryPingCallHandler>();

            Assert.Contains(manifest.Queues, q => q.QueueName == "secondary-ping");
        }

        [Fact]
        public void AfterMessageStreamHandlerForTheSameType_Throws()
        {
            var flowlyBuilder = FakeQueueAndStreamFlowlyBuilder.WithProviders("primary");
            flowlyBuilder.AddMessageStreamHandler<PingMessage, PingStreamHandler>();

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddCallHandler<PingMessage, PingCallHandler>());

            Assert.Contains("as a message stream by AddMessageStreamHandler<PingMessage, PingStreamHandler>()", exception.Message);
            Assert.Contains("as a queue by handler PingCallHandler for PingMessage", exception.Message);
        }

        [Fact]
        public void WithMessageTypeThatDoesNotImplementIReturns_Throws()
        {
            var (flowlyBuilder, _) = CreateBuilder("primary", instanceName: null);

            Assert.Throws<InvalidOperationException>(
                () => flowlyBuilder.AddCallHandler<PlainMessage, PlainCallHandler>());
        }
    }

    private static (IFlowlyBuilder FlowlyBuilder, ProviderQueueManifest Manifest) CreateBuilder(
        string providerName,
        string? instanceName,
        TimeSpan? globalTimeout = null,
        ITransportClient? client = null)
    {
        var services = new ServiceCollection();

        var flowlyOptions = new FlowlyOptions
        {
            InstanceName = instanceName,
            MessageCallTimeout = globalTimeout ?? TimeSpan.FromMinutes(2)
        };
        services.AddSingleton(flowlyOptions);

        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, client ?? new StubMessageBusClient(), null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);

        var manifest = new ProviderQueueManifest(providerName, true, "Stub");
        services.AddSingleton(manifest);
        services.AddSingleton<ITopologyNameResolver, KebabCaseTopologyNameResolver>();
        services.AddSingleton<IHandlerSettingsFactory, HandlerSettingsFactory>();
        services.AddSingleton<IQueueRegistrar, QueueRegistrar>();

        return (new StubFlowlyBuilder(services), manifest);
    }

    private static void AddProvider(IServiceCollection services, string providerName, IMessageBusClient messageBusClient)
    {
        ProviderNameResolver.GetRegistry(services).Register(providerName, messageBusClient, null);
        services.AddSingleton(new ProviderQueueManifest(providerName, false, "Stub"));
    }

    private record PingMessage(string Payload) : IReturns<PongMessage>;
    private record SlowPingMessage(string Payload) : IReturns<PongMessage>;

    [ProviderAffinity("secondary")]
    private record SecondaryPingMessage(string Payload) : IReturns<PongMessage>;

    [QueueName("ping")]
    [ProviderAffinity("secondary")]
    private record SameQueueSecondaryPingMessage(string Payload) : IReturns<PongMessage>;

    private record CountMessage : IReturns<CountReply>;
    private record PongMessage(string Echo);
    private record CountReply(int Count);
    private record PlainMessage(string Text);

    [QueueName("ping-reply-sender")]
    private record ReplyQueueNamedReading;

    private sealed class PingStreamHandler : MessageStreamHandler<PingMessage>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<PingMessage> messageContext) => Task.CompletedTask;
    }

    private sealed class SecondaryPingCallHandler : CallHandler<SecondaryPingMessage, PongMessage>
    {
        protected override Task<PongMessage> Handle(IMessageContext<SecondaryPingMessage> messageContext)
            => Task.FromResult(new PongMessage(messageContext.Message.Payload));
    }

    private sealed class PingCallHandler : CallHandler<PingMessage, PongMessage>
    {
        protected override Task<PongMessage> Handle(IMessageContext<PingMessage> messageContext)
            => Task.FromResult(new PongMessage(messageContext.Message.Payload));
    }

    private sealed class PlainCallHandler : MessageHandler<PlainMessage>
    {
        public override Task Handle(IMessageContext<PlainMessage> messageContext) => Task.CompletedTask;
    }

    private sealed class CountingSendStepRunner : ISendStepRunner
    {
        public int Runs { get; private set; }

        public Task Run(object message, CancellationToken cancellationToken, SendStepDelegate send)
        {
            Runs++;

            return Task.CompletedTask;
        }
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private sealed class RecordingMessageBusClient : IMessageBusClient
    {
        public List<(string QueueName, Type MessageType)> ConsumedQueues { get; } = [];
        public string MessagingSystem => "Stub";

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options)
        {
            ConsumedQueues.Add((queueName, typeof(TMessage)));

            return Task.FromResult<IMessageBusProcessor<TMessage>>(new IdleMessageBusProcessor<TMessage>());
        }

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotSupportedException();
        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotSupportedException();
        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotSupportedException();
        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class IdleMessageBusProcessor<TMessage> : IMessageBusProcessor<TMessage>
    {
        public event Func<IReceivedMessage<TMessage>, CancellationToken, Task> ProcessMessage { add { } remove { } }
        public event Func<ErrorDetails, Task> ProcessError { add { } remove { } }

        public Task StartProcessingMessages(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopProcessing(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubMessageBusClient : IMessageBusClient
    {
        public string MessagingSystem => "Stub";
        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotSupportedException();
        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotSupportedException();
        public Task<IMessageBusSender> CreateMessageBusSender(string queueName) => throw new NotSupportedException();
        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotSupportedException();
        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
