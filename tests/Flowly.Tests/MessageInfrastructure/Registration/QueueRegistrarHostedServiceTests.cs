using Flowly.MessageInfrastructure.Events.Registration;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flowly.Tests.MessageInfrastructure.Registration;

public class QueueRegistrarHostedServiceTests
{
    public class StartAsync
    {
        [Fact]
        public async Task NoTransportProviderRegistered_Throws()
        {
            var service = Build();

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
        }

        [Fact]
        public async Task ValidatorIsCalled()
        {
            var validator = new SpyConflictValidator();
            var service = Build(
                topologyCreators: [("asb", new SpyTopologyCreator())],
                validator: validator);

            await service.StartAsync(CancellationToken.None);

            Assert.True(validator.WasCalled);
        }

        [Fact]
        public async Task ValidatorThrows_ExceptionPropagatesAndTopologyIsNotCreated()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var validator = new ThrowingConflictValidator();
            var service = Build(
                [manifest],
                [("asb", topologyCreator)],
                validator);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));

            Assert.False(topologyCreator.WasCalled);
        }

        [Fact]
        public async Task TopologyCreationEnabled_CallsCreateTopologyForEachManifest()
        {
            var creatorA = new SpyTopologyCreator();
            var creatorB = new SpyTopologyCreator();
            var manifests = new[]
            {
                ManifestWith("asb", "AzureServiceBus", "order-placed"),
                ManifestWith("rabbit", "RabbitMQ", "invoice-created")
            };
            var service = Build(
                manifests,
                [("asb", creatorA), ("rabbit", creatorB)],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);

            Assert.True(creatorA.WasCalled);
            Assert.True(creatorB.WasCalled);
        }

        [Fact]
        public async Task TopologyCreationGloballyDisabled_DoesNotCallCreateTopology()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", topologyCreator)],
                createTopology: false);

            await service.StartAsync(CancellationToken.None);

            Assert.False(topologyCreator.WasCalled);
        }

        [Fact]
        public async Task TransportOverrideDisabled_SkipsTopologyEvenWhenGloballyEnabled()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", topologyCreator)],
                createTopology: true,
                transportOverrides: [("asb", false)]);

            await service.StartAsync(CancellationToken.None);

            Assert.False(topologyCreator.WasCalled);
        }

        [Fact]
        public async Task TransportOverrideEnabled_CreatesTopologyEvenWhenGloballyDisabled()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", topologyCreator)],
                createTopology: false,
                transportOverrides: [("asb", true)]);

            await service.StartAsync(CancellationToken.None);

            Assert.True(topologyCreator.WasCalled);
        }

        [Fact]
        public async Task QueueDescription_DefaultsAppliedWhenSettingsAreNull()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", topologyCreator)]);

            await service.StartAsync(CancellationToken.None);

            var description = Assert.Single(topologyCreator.ReceivedDescriptions);
            Assert.Equal("order-placed", description.Name);
            Assert.Equal(TimeSpan.FromDays(1), description.DefaultMessageTimeToLive);
            Assert.Equal(TimeSpan.FromMinutes(5), description.LockDuration);
            Assert.True(description.DeadLetterOnMessageExpiration);
        }

        [Fact]
        public async Task QueueDescription_ExplicitSettingsArePreserved()
        {
            var ttl = TimeSpan.FromDays(7);
            var lockDuration = TimeSpan.FromMinutes(10);
            var topologyCreator = new SpyTopologyCreator();
            var manifest = new ProviderQueueManifest("asb", true, "AzureServiceBus");
            manifest.Add(new DeferredQueueRegistration(
                "order-placed",
                DefaultMessageTimeToLive: ttl,
                DeadLetterOnMessageExpiration: false,
                LockDuration: lockDuration));
            var service = Build(
                [manifest],
                [("asb", topologyCreator)]);

            await service.StartAsync(CancellationToken.None);

            var description = Assert.Single(topologyCreator.ReceivedDescriptions);
            Assert.Equal(ttl, description.DefaultMessageTimeToLive);
            Assert.Equal(lockDuration, description.LockDuration);
            Assert.False(description.DeadLetterOnMessageExpiration);
        }

        [Fact]
        public async Task ReplyQueueRegistration_PassesReplyQueueDescription()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = new ProviderQueueManifest("rabbitmq", true, "RabbitMQ");
            manifest.Add(new DeferredQueueRegistration("ask-reply-caller", IsReplyQueue: true));
            var service = Build(
                [manifest],
                [("rabbitmq", topologyCreator)]);

            await service.StartAsync(CancellationToken.None);

            var description = Assert.Single(topologyCreator.ReceivedDescriptions);
            Assert.IsAssignableFrom<IReplyQueueDescription>(description);
            Assert.Equal("ask-reply-caller", description.Name);
        }

        [Fact]
        public async Task HandlerQueueRegistration_DoesNotPassReplyQueueDescription()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("rabbitmq", "RabbitMQ", "ask");
            var service = Build(
                [manifest],
                [("rabbitmq", topologyCreator)]);

            await service.StartAsync(CancellationToken.None);

            Assert.IsNotAssignableFrom<IReplyQueueDescription>(Assert.Single(topologyCreator.ReceivedDescriptions));
        }

        [Fact]
        public async Task MultipleQueuesInManifest_AllPassedToTopologyCreator()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed", "invoice-created", "payment-processed");
            var service = Build(
                [manifest],
                [("asb", topologyCreator)]);

            await service.StartAsync(CancellationToken.None);

            Assert.Equal(3, topologyCreator.ReceivedDescriptions.Count);
        }

        [Fact]
        public async Task PassesCancellationTokenToTopologyCreator()
        {
            using var cts = new CancellationTokenSource();
            var topologyCreator = new SpyTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", topologyCreator)]);

            await service.StartAsync(cts.Token);

            Assert.Equal(cts.Token, topologyCreator.ReceivedCancellationToken);
        }

        [Fact]
        public async Task WhenTopologyCreationDisabled_CallsAllValidatorsRegisteredForTheProvider()
        {
            var firstValidator = new SpyTopologyValidator("asb");
            var secondValidator = new SpyTopologyValidator("asb");
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", new SpyTopologyCreator())],
                topologyValidators: [firstValidator, secondValidator],
                createTopology: false);

            await service.StartAsync(CancellationToken.None);

            Assert.True(firstValidator.WasCalled);
            Assert.True(secondValidator.WasCalled);
        }

        [Fact]
        public async Task WhenTopologyCreationDisabled_PassesCancellationTokenToValidator()
        {
            using var cts = new CancellationTokenSource();
            var topologyValidator = new SpyTopologyValidator("asb");
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            var service = Build(
                [manifest],
                [("asb", new SpyTopologyCreator())],
                topologyValidators: [topologyValidator],
                createTopology: false);

            await service.StartAsync(cts.Token);

            Assert.Equal(cts.Token, topologyValidator.ReceivedCancellationToken);
        }

        [Fact]
        public async Task TopologyCreationEnabledAndProviderHasNoQueueCreator_DoesNotThrow()
        {
            var manifest = ManifestWith("streams", "Streams", "telemetry-reading");
            var service = Build(
                [manifest],
                providersWithoutQueueCreator: ["streams"],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);
        }

        [Fact]
        public async Task TopologyCreationEnabledAndProviderHasNoQueueCreator_StillCreatesQueueTopologyForOtherProviders()
        {
            var topologyCreator = new SpyTopologyCreator();
            var manifests = new[]
            {
                ManifestWith("streams", "Streams", "telemetry-reading"),
                ManifestWith("asb", "AzureServiceBus", "order-placed")
            };
            var service = Build(
                manifests,
                [("asb", topologyCreator)],
                providersWithoutQueueCreator: ["streams"],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);

            Assert.Equal("order-placed", Assert.Single(topologyCreator.ReceivedDescriptions).Name);
        }

        [Fact]
        public async Task TopologyCreationEnabledAndProviderHasNoQueueCreator_StillCreatesEventTopology()
        {
            var eventTopologyCreator = new SpyEventTopologyCreator();
            var manifest = ManifestWith("hybrid", "Hybrid");
            manifest.AddEvent(new DeferredEventRegistration("order-events", null));
            var service = Build(
                [manifest],
                providersWithoutQueueCreator: ["hybrid"],
                eventTopologyCreators: [("hybrid", eventTopologyCreator)],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);

            Assert.Equal("order-events", Assert.Single(eventTopologyCreator.ReceivedDescriptions).TopicName);
        }

        [Fact]
        public async Task TopologyCreationEnabledAndProviderHasQueueCreator_CreatesQueueAndEventTopology()
        {
            var topologyCreator = new SpyTopologyCreator();
            var eventTopologyCreator = new SpyEventTopologyCreator();
            var manifest = ManifestWith("asb", "AzureServiceBus", "order-placed");
            manifest.AddEvent(new DeferredEventRegistration("order-events", null));
            var service = Build(
                [manifest],
                [("asb", topologyCreator)],
                eventTopologyCreators: [("asb", eventTopologyCreator)],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);

            Assert.True(topologyCreator.WasCalled);
            Assert.Equal("order-events", Assert.Single(eventTopologyCreator.ReceivedDescriptions).TopicName);
        }

        [Fact]
        public async Task TopologyCreationDisabledAndProviderHasNoQueueCreator_CallsValidators()
        {
            var topologyValidator = new SpyTopologyValidator("streams");
            var manifest = ManifestWith("streams", "Streams", "telemetry-reading");
            var service = Build(
                [manifest],
                providersWithoutQueueCreator: ["streams"],
                topologyValidators: [topologyValidator],
                createTopology: false);

            await service.StartAsync(CancellationToken.None);

            Assert.True(topologyValidator.WasCalled);
        }

        [Fact]
        public async Task TransportOverrideDisabledAndProviderHasNoQueueCreator_StillCallsValidatorsWhenTopologyCreationIsRequested()
        {
            var topologyValidator = new SpyTopologyValidator("streams");
            var manifest = ManifestWith("streams", "Streams", "telemetry-reading");
            var service = Build(
                [manifest],
                providersWithoutQueueCreator: ["streams"],
                transportOverrides: [("streams", false)],
                topologyValidators: [topologyValidator],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);

            Assert.True(topologyValidator.WasCalled);
        }

        [Fact]
        public async Task TopologyCreationEnabledAndProviderHasNoQueueCreator_DoesNotCallValidators()
        {
            var topologyValidator = new SpyTopologyValidator("streams");
            var manifest = ManifestWith("streams", "Streams", "telemetry-reading");
            var service = Build(
                [manifest],
                providersWithoutQueueCreator: ["streams"],
                topologyValidators: [topologyValidator],
                createTopology: true);

            await service.StartAsync(CancellationToken.None);

            Assert.False(topologyValidator.WasCalled);
        }

        private static QueueRegistrarHostedService Build(
            IEnumerable<ProviderQueueManifest>? manifests = null,
            IEnumerable<(string ProviderName, SpyTopologyCreator Creator)>? topologyCreators = null,
            ICrossProviderConflictValidator? validator = null,
            bool createTopology = true,
            IEnumerable<(string ProviderName, bool Override)>? transportOverrides = null,
            IEnumerable<IMessagingTopologyValidator>? topologyValidators = null,
            IEnumerable<string>? providersWithoutQueueCreator = null,
            IEnumerable<(string ProviderName, SpyEventTopologyCreator Creator)>? eventTopologyCreators = null)
        {
            manifests ??= [];
            topologyCreators ??= [];
            validator ??= new SpyConflictValidator();

            var clientRegistry = new MessageBusClientRegistry();
            var topologyRegistry = new MessagingTopologyCreatorRegistry();
            var eventTopologyRegistry = new EventTopologyCreatorRegistry();

            var overrides = (transportOverrides ?? []).ToDictionary(x => x.ProviderName, x => (bool?)x.Override);

            foreach (var (providerName, creator) in topologyCreators)
            {
                var topologyOverride = overrides.TryGetValue(providerName, out var value) ? value : null;
                clientRegistry.Register(providerName, new StubMessageBusClient(), topologyOverride);
                topologyRegistry.Register(providerName, creator);
            }

            foreach (var providerName in providersWithoutQueueCreator ?? [])
            {
                var topologyOverride = overrides.TryGetValue(providerName, out var value) ? value : null;
                clientRegistry.Register(providerName, new StubMessageBusClient(), topologyOverride);
            }

            foreach (var (providerName, creator) in eventTopologyCreators ?? [])
            {
                eventTopologyRegistry.Register(providerName, creator);
            }

            return new QueueRegistrarHostedService(
                manifests,
                clientRegistry,
                topologyRegistry,
                eventTopologyRegistry,
                topologyValidators ?? [],
                validator,
                new FlowlyOptions { CreateTopology = createTopology },
                new NullLogger<QueueRegistrarHostedService>());
        }

        private static ProviderQueueManifest ManifestWith(string providerName, string transportType, params string[] queueNames)
        {
            var manifest = new ProviderQueueManifest(providerName, true, transportType);

            foreach (var queueName in queueNames)
                manifest.Add(new DeferredQueueRegistration(queueName));

            return manifest;
        }

        private sealed class SpyConflictValidator : ICrossProviderConflictValidator
        {
            public bool WasCalled { get; private set; }

            public void Validate(IEnumerable<ProviderQueueManifest> manifests)
            {
                WasCalled = true;
            }
        }

        private sealed class ThrowingConflictValidator : ICrossProviderConflictValidator
        {
            public void Validate(IEnumerable<ProviderQueueManifest> manifests)
            {
                throw new InvalidOperationException("Simulated conflict.");
            }
        }

        private sealed class SpyTopologyCreator : IMessagingTopologyCreator
        {
            public bool WasCalled { get; private set; }
            public List<IQueueDescription> ReceivedDescriptions { get; } = [];
            public CancellationToken ReceivedCancellationToken { get; private set; }

            public Task CreateTopology(IReadOnlyCollection<IQueueDescription> queueDescriptions, CancellationToken cancellationToken)
            {
                WasCalled = true;
                ReceivedDescriptions.AddRange(queueDescriptions);
                ReceivedCancellationToken = cancellationToken;
                return Task.CompletedTask;
            }
        }

        private sealed class SpyEventTopologyCreator : IEventTopologyCreator
        {
            public List<IEventDescription> ReceivedDescriptions { get; } = [];

            public Task CreateEventTopology(IReadOnlyCollection<IEventDescription> eventDescriptions, CancellationToken cancellationToken)
            {
                ReceivedDescriptions.AddRange(eventDescriptions);
                return Task.CompletedTask;
            }
        }

        private sealed class SpyTopologyValidator(string providerName) : IMessagingTopologyValidator
        {
            public CancellationToken ReceivedCancellationToken { get; private set; }
            public bool WasCalled { get; private set; }
            public string ProviderName => providerName;

            public Task Validate(IReadOnlyCollection<IQueueDescription> queueDescriptions, CancellationToken cancellationToken)
            {
                WasCalled = true;
                ReceivedCancellationToken = cancellationToken;
                return Task.CompletedTask;
            }
        }

        private sealed class StubMessageBusClient : IMessageBusClient
        {
            public string MessagingSystem => "stub";

            public Task<IMessageBusReceiver> CreateReceiver(string queueName)
            {
                throw new NotImplementedException();
            }

            public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options)
            {
                throw new NotImplementedException();
            }

            public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options)
            {
                throw new NotImplementedException();
            }

            public Task<IMessageBusSender> CreateMessageBusSender(string queueName)
            {
                throw new NotImplementedException();
            }

            public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName)
            {
                throw new NotImplementedException();
            }

            public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default)
            {
                throw new NotImplementedException();
            }
        }
    }
}