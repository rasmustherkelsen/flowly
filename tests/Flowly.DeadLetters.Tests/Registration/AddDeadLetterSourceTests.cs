using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Flowly.DeadLetters.Tests.Registration;

public class AddDeadLetterSourceTests
{
    private static IFlowlyBuilder BuildFlowlyBuilder(ServiceCollection? services = null)
    {
        services ??= new ServiceCollection();
        services.AddSingleton<IMessageBusClientRegistry>(new StubMessageBusClientRegistry("primary"));
        return new StubFlowlyBuilder(services);
    }

    private static IFlowlyBuilder BuildFlowlyBuilderWithDeadLetterTracking(ServiceCollection? services = null)
    {
        var flowlyBuilder = BuildFlowlyBuilder(services);
        flowlyBuilder.AddDeadLetterTracking(_ => { });
        return flowlyBuilder;
    }

    public class WhenDeadLetterTrackingNotConfigured
    {
        [Fact]
        public void ThrowsInvalidOperationException()
        {
            var flowlyBuilder = BuildFlowlyBuilder();

            Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddDeadLetterSource<OrderMessage>());
        }
    }

    public class WhenProviderIsStreamOnly
    {
        [Fact]
        public void ThrowsInvalidOperationExceptionNamingTheMissingCapability()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", new FakeStreamOnlyClient(), null);
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            var flowlyBuilder = new StubFlowlyBuilder(services);
            flowlyBuilder.AddDeadLetterTracking(_ => { });

            var exception = Assert.Throws<InvalidOperationException>(() => flowlyBuilder.AddDeadLetterSource<OrderMessage>());

            Assert.Contains("requires a provider that supports queue-based messaging", exception.Message);
            Assert.Contains("primary (message streaming)", exception.Message);
        }
    }

    public class WhenDeadLetterTrackingIsConfigured
    {
        [Fact]
        public void RegistersIngestionSettingsWithCorrectQueueName()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<OrderMessage>();

            var settings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(DeadLetterIngestionSettings))
                .Select(s => s.ImplementationInstance)
                .OfType<DeadLetterIngestionSettings>()
                .FirstOrDefault();

            Assert.NotNull(settings);
            Assert.Equal("order", settings.QueueName);
        }

        [Fact]
        public void RegistersIngestionSettingsWithCorrectProviderName()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<OrderMessage>();

            var settings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(DeadLetterIngestionSettings))
                .Select(s => s.ImplementationInstance)
                .OfType<DeadLetterIngestionSettings>()
                .FirstOrDefault();

            Assert.NotNull(settings);
            Assert.Equal("primary", settings.ProviderName);
        }

        [Fact]
        public void RegistersIngestionBackgroundService()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<OrderMessage>();

            var ingestionService = Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(flowlyBuilder.Services));

            Assert.Equal("order", ingestionService.Settings.QueueName);
        }

        [Fact]
        public void TwoDistinctMessages_RegistersOneIngestionServicePerQueue()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<OrderMessage>();
            flowlyBuilder.AddDeadLetterSource<PaymentMessage>();

            var queueNames = ResolveHostedServices<DeadLetterIngestionBackgroundService>(flowlyBuilder.Services).Select(s => s.Settings.QueueName).Order();

            Assert.Equal(["order", "payment"], queueNames);
        }

        [Fact]
        public void CallingTwiceForSameMessage_DoesNotRegisterDuplicate()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<OrderMessage>();
            flowlyBuilder.AddDeadLetterSource<OrderMessage>();

            var count = flowlyBuilder.Services
                .Count(s => s.ServiceType == typeof(DeadLetterIngestionSettings));

            Assert.Equal(1, count);
            Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(flowlyBuilder.Services));
        }

        [Fact]
        public void SameQueueNameOnTwoProviders_RegistersAnIngestionServiceForEach()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", new FakeMessageBusClient(), null);
            registry.Register("Secondary", new FakeMessageBusClient(), null);
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            var flowlyBuilder = new StubFlowlyBuilder(services);
            flowlyBuilder.AddDeadLetterTracking(_ => { });

            flowlyBuilder.AddDeadLetterSource<SharedPrimaryMessage>();
            flowlyBuilder.AddDeadLetterSource<SharedSecondaryMessage>();

            var providers = ResolveHostedServices<DeadLetterIngestionBackgroundService>(flowlyBuilder.Services).Select(s => (s.Settings.ProviderName, s.Settings.QueueName)).Order();
            Assert.Equal([("primary", "shared"), ("Secondary", "shared")], providers);
        }

        [Fact]
        public void SameQueueNameOnTheSameProviderDifferingInCase_RegistersOneIngestionService()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<SharedPrimaryMessage>();
            flowlyBuilder.AddDeadLetterSource<SharedUpperCasePrimaryMessage>();

            Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(flowlyBuilder.Services));
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public void WithProviderAffinity_RegistersIngestionSettingsWithTheProviderNameAsRegistered(string registeredProviderName)
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", new FakeMessageBusClient(), null);
            registry.Register(registeredProviderName, new FakeMessageBusClient(), null);
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            var flowlyBuilder = new StubFlowlyBuilder(services);
            flowlyBuilder.AddDeadLetterTracking(_ => { });

            flowlyBuilder.AddDeadLetterSource<SecondaryMessage>();

            var settings = flowlyBuilder.Services.Select(s => s.ImplementationInstance).OfType<DeadLetterIngestionSettings>().Single();
            Assert.Equal(registeredProviderName, settings.ProviderName);
        }

        [Fact]
        public void TwoDistinctMessages_BothRegistered()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<OrderMessage>();
            flowlyBuilder.AddDeadLetterSource<PaymentMessage>();

            var count = flowlyBuilder.Services
                .Count(s => s.ServiceType == typeof(DeadLetterIngestionSettings));

            Assert.Equal(2, count);
        }

        [Fact]
        public void RespectsQueueNameAttribute()
        {
            var flowlyBuilder = BuildFlowlyBuilderWithDeadLetterTracking();

            flowlyBuilder.AddDeadLetterSource<CustomQueueMessage>();

            var settings = flowlyBuilder.Services
                .Where(s => s.ServiceType == typeof(DeadLetterIngestionSettings))
                .Select(s => s.ImplementationInstance)
                .OfType<DeadLetterIngestionSettings>()
                .FirstOrDefault();

            Assert.NotNull(settings);
            Assert.Equal("custom-queue", settings.QueueName);
        }
    }

    private static List<THostedService> ResolveHostedServices<THostedService>(IServiceCollection services)
    {
        services.AddLogging();
        services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });

        using var serviceProvider = services.BuildServiceProvider();

        return serviceProvider.GetServices<IHostedService>().OfType<THostedService>().ToList();
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private sealed class StubMessageBusClientRegistry(string primaryProviderName) : IMessageBusClientRegistry
    {
        public string PrimaryProviderName => primaryProviderName;

        public IMessageBusClient GetClient(string providerName) => new FakeMessageBusClient();
        public bool IsRegistered(string providerName) => true;
        public IReadOnlyList<RegisteredTransport> GetAll() => [new RegisteredTransport(primaryProviderName, true, null)];
        public void Register(string providerName, IMessageBusClient messageBusClient, bool? createTopologyOverride) { }
    }

    private record OrderMessage;

    [ProviderAffinity("Secondary")]
    private record SecondaryMessage;
    private record PaymentMessage;

    [QueueName("custom-queue")]
    private record CustomQueueMessage;

    [QueueName("shared")]
    private record SharedPrimaryMessage;

    [QueueName("SHARED")]
    private record SharedUpperCasePrimaryMessage;

    [QueueName("shared")]
    [ProviderAffinity("Secondary")]
    private record SharedSecondaryMessage;
}
