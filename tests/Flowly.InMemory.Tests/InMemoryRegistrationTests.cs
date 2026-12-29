using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Events.BackgroundServices;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Flowly.InMemory.Tests;

public class InMemoryRegistrationTests
{
    private static (IFlowlyBuilder builder, FakeMessageBusClientRegistry registry) CreateBuilder()
    {
        var services = new ServiceCollection();
        var registry = new FakeMessageBusClientRegistry();
        var topologyRegistry = new FakeMessagingTopologyCreatorRegistry();
        var eventTopologyRegistry = new FakeEventTopologyCreatorRegistry();

        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton<IMessagingTopologyCreatorRegistry>(topologyRegistry);
        services.AddSingleton<IEventTopologyCreatorRegistry>(eventTopologyRegistry);

        var builder = new FakeFlowlyBuilder(services, new ConfigurationBuilder().Build());

        return (builder, registry);
    }

    public class UseInMemory
    {
        [Fact]
        public void RegistersTopologyCreatorForTheProvider()
        {
            var (builder, _) = CreateBuilder();

            builder.UseInMemory();

            var topologyRegistry = builder.Services.Select(service => service.ImplementationInstance).OfType<FakeMessagingTopologyCreatorRegistry>().Single();
            Assert.NotNull(topologyRegistry.Creators["in-memory"]);
        }

        [Fact]
        public void RegistersEventTopologyCreatorForTheProvider()
        {
            var (builder, _) = CreateBuilder();

            builder.UseInMemory();

            var eventTopologyRegistry = builder.Services.Select(service => service.ImplementationInstance).OfType<FakeEventTopologyCreatorRegistry>().Single();
            Assert.NotNull(eventTopologyRegistry.Creators["in-memory"]);
        }

        [Fact]
        public void EnablesTopologyCreationForTheProvider()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseInMemory();

            Assert.True(registry.GetAll()[0].CreateTopologyOverride);
        }

        [Fact]
        public void RegistersProviderAsPrimary()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseInMemory();

            Assert.Single(registry.GetAll());
            Assert.True(registry.GetAll()[0].IsPrimary);
        }

        [Fact]
        public void WithoutName_RegistersWithDefaultProviderName()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseInMemory();

            Assert.Equal("in-memory", registry.GetAll()[0].Name);
        }

        [Fact]
        public void WithExplicitName_RegistersWithThatName()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseInMemory(name: "secondary");

            Assert.Equal("secondary", registry.GetAll()[0].Name);
        }

        [Fact]
        public void RegistersHostedScheduler()
        {
            var (builder, _) = CreateBuilder();

            builder.UseInMemory();

            var hostedServiceDescriptors = builder.Services
                .Where(s => s.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService))
                .ToList();

            Assert.Single(hostedServiceDescriptors);
        }
    }

    public class UseInMemoryMultipleProviders
    {
        [Fact]
        public void SecondCallWithoutName_ThrowsInvalidOperationException()
        {
            var (builder, _) = CreateBuilder();
            builder.UseInMemory();

            Assert.Throws<InvalidOperationException>(() => builder.UseInMemory());
        }

        [Fact]
        public void SecondCallWithName_RegistersBothProviders()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseInMemory();
            builder.UseInMemory(name: "secondary");

            Assert.Equal(2, registry.GetAll().Count);
        }

        [Fact]
        public void SecondCallWithName_RegistersOneHostedSchedulerPerProvider()
        {
            var (builder, _) = CreateBuilder();

            builder.UseInMemory();
            builder.UseInMemory(name: "secondary");

            using var serviceProvider = builder.Services.BuildServiceProvider();
            var schedulers = serviceProvider.GetServices<IHostedService>().OfType<InMemoryScheduler>().ToList();

            Assert.Equal(2, schedulers.Count);
            Assert.NotSame(schedulers[0], schedulers[1]);
        }
    }

    public class RegistrationOrderIndependenceForStreamManifest
    {
        private static (IFlowlyBuilder builder, MessageBusClientRegistry registry) CreateRealBuilder()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();

            services.AddSingleton<IMessageBusClientRegistry>(registry);
            services.AddSingleton<IMessagingTopologyCreatorRegistry>(new FakeMessagingTopologyCreatorRegistry());
            services.AddSingleton<IEventTopologyCreatorRegistry>(new FakeEventTopologyCreatorRegistry());

            var builder = new FakeFlowlyBuilder(services, new ConfigurationBuilder().Build());
            return (builder, registry);
        }

        [Fact]
        public async Task ManifestPopulatedByRecorderAfterUseInMemory_StillReachesTheBrokerCreatedByUseInMemory()
        {
            var (builder, registry) = CreateRealBuilder();

            // UseInMemory() constructs InMemoryBroker (and captures a StreamQueueManifest reference) before any
            // stream queue has been marked — AddMessageRecorder<T>() only marks "telemetry-reading" as a stream
            // afterward. This proves the broker observes that later mutation rather than a stale/empty snapshot.
            builder.UseInMemory();
            builder.AddMessageRecorder<TelemetryReading>();

            var client = (InMemoryMessageBusClient)registry.GetClient("in-memory");

            var sender = await client.CreateMessageBusSender("telemetry-reading");
            await sender.SendMessage(new TelemetryReading(), MessageProperties.Empty);

            var processor = await client.CreateStreamProcessor<TelemetryReading>(
                "telemetry-reading",
                StartPosition.First(),
                new MessageBusProcessorOptions(1, MessageBusReceiveMode.PeekLock));

            TelemetryReading? received = null;
            processor.ProcessMessage += (msg, _) =>
            {
                received = msg.Body;
                return Task.CompletedTask;
            };

            await processor.StartProcessingMessages();
            await WaitUntil(() => received is not null);
            await processor.StopProcessing(CancellationToken.None);

            Assert.NotNull(received);
        }

        private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition() && DateTime.UtcNow < deadline)
                await Task.Delay(10);

            Assert.True(condition(), "Condition was not met within timeout.");
        }

        private record TelemetryReading;
    }

    public class EventTopologyPreCreation
    {
        [Fact]
        public async Task EventRaisedAfterQueueRegistrarStarts_IsDeliveredWhenEventHandlerStartsLater()
        {
            var received = new TaskCompletionSource<OrderPlaced>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hostBuilder = Host.CreateApplicationBuilder();
            hostBuilder.Services.AddSingleton(received);
            hostBuilder.AddFlowly(
                options => options.CreateTopology = false,
                flowly =>
                {
                    flowly
                        .UseInMemory()
                        .AddEventSubmitter<OrderPlaced>()
                        .AddEventHandler<OrderPlaced, RecordingOrderPlacedHandler>();
                });

            using var host = hostBuilder.Build();
            var hostedServices = host.Services.GetServices<IHostedService>().ToList();
            var queueRegistrar = hostedServices.OfType<QueueRegistrarHostedService>().Single();
            var eventHandlerService = hostedServices.OfType<EventHandlerBackgroundService<OrderPlaced, RecordingOrderPlacedHandler>>().Single();

            await queueRegistrar.StartAsync(CancellationToken.None);

            await using (var sendScope = host.Services.CreateAsyncScope())
            {
                var eventSender = sendScope.ServiceProvider.GetRequiredService<IEventSender>();
                await eventSender.RaiseEvent(new OrderPlaced("order-1"));
            }

            await eventHandlerService.StartAsync(CancellationToken.None);

            try
            {
                var delivered = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("order-1", delivered.OrderId);
            }
            finally
            {
                await eventHandlerService.StopAsync(CancellationToken.None);
            }
        }
    }

    private record OrderPlaced(string OrderId);

    private sealed class RecordingOrderPlacedHandler(TaskCompletionSource<OrderPlaced> received) : EventHandlerBase<OrderPlaced>
    {
        public override Task Handle(IEventContext<OrderPlaced> eventContext, CancellationToken cancellationToken)
        {
            received.TrySetResult(eventContext.Event);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFlowlyBuilder(IServiceCollection services, IConfiguration configuration) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => configuration;
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private sealed class FakeMessageBusClientRegistry : IMessageBusClientRegistry
    {
        private readonly List<RegisteredTransport> _transports = [];

        public string PrimaryProviderName => _transports.First(t => t.IsPrimary).Name;

        public void Register(string providerName, IMessageBusClient client, bool? createTopologyOverride)
        {
            var isPrimary = _transports.Count == 0;
            _transports.Add(new RegisteredTransport(providerName, isPrimary, createTopologyOverride));
        }

        public IMessageBusClient GetClient(string providerName) => throw new NotImplementedException();

        public bool IsRegistered(string providerName)
            => _transports.Any(t => string.Equals(t.Name, providerName, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<RegisteredTransport> GetAll() => _transports;
    }

    private sealed class FakeMessagingTopologyCreatorRegistry : IMessagingTopologyCreatorRegistry
    {
        public Dictionary<string, IMessagingTopologyCreator> Creators { get; } = [];

        public void Register(string providerName, IMessagingTopologyCreator creator)
        {
            Creators[providerName] = creator;
        }

        public IMessagingTopologyCreator? TryGetCreator(string providerName) => Creators.GetValueOrDefault(providerName);
    }

    private sealed class FakeEventTopologyCreatorRegistry : IEventTopologyCreatorRegistry
    {
        public Dictionary<string, IEventTopologyCreator> Creators { get; } = [];

        public void Register(string providerName, IEventTopologyCreator creator)
        {
            Creators[providerName] = creator;
        }

        public IEventTopologyCreator? TryGetCreator(string providerName) => Creators.GetValueOrDefault(providerName);
    }
}
