using System.Net;
using System.Net.Sockets;
using Azure.Core;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Flowly.AzureServiceBus.Tests;

public class AzureServiceBusRegistrationTests
{
    private static (IFlowlyBuilder builder, FakeMessageBusClientRegistry registry) CreateBuilder(IConfiguration? configuration = null)
    {
        var services = new ServiceCollection();
        var registry = new FakeMessageBusClientRegistry();
        var topologyRegistry = new FakeMessagingTopologyCreatorRegistry();
        var eventTopologyRegistry = new FakeEventTopologyCreatorRegistry();

        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton<IMessagingTopologyCreatorRegistry>(topologyRegistry);
        services.AddSingleton<IEventTopologyCreatorRegistry>(eventTopologyRegistry);

        var builder = new FakeFlowlyBuilder(services, configuration ?? new ConfigurationBuilder().Build());

        return (builder, registry);
    }

    private static AzureServiceBusHealthCheck GetRegisteredHealthCheck(IServiceCollection services)
    {
        using var serviceProvider = services.BuildServiceProvider();
        var registration = Assert.Single(serviceProvider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);

        return Assert.IsType<AzureServiceBusHealthCheck>(registration.Factory(serviceProvider));
    }

    private static IMessagingTopologyCreator GetRegisteredTopologyCreator(IServiceCollection services)
        => services
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<FakeMessagingTopologyCreatorRegistry>()
            .Single()
            .Creators["azure-service-bus"];

    public class UseAzureServiceBusWithTokenCredential
    {
        [Fact]
        public void RegistersTopologyCreatorForTheProvider()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());

            var topologyRegistry = builder.Services.Select(service => service.ImplementationInstance).OfType<FakeMessagingTopologyCreatorRegistry>().Single();
            Assert.NotNull(topologyRegistry.Creators["azure-service-bus"]);
        }

        [Fact]
        public void RegistersProviderAsPrimary()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());

            Assert.Single(registry.GetAll());
            Assert.True(registry.GetAll()[0].IsPrimary);
        }

        [Fact]
        public void WithoutName_RegistersWithDefaultProviderName()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());

            Assert.Equal("azure-service-bus", registry.GetAll()[0].Name);
        }

        [Fact]
        public void WithExplicitName_RegistersWithThatName()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseAzureServiceBus(
                "testnamespace.servicebus.windows.net",
                new FakeTokenCredential(),
                "Primary");

            Assert.Equal("Primary", registry.GetAll()[0].Name);
        }

        [Fact]
        public void WithConfigKey_ResolvesNamespaceFromConfiguration()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ServiceBusNamespace"] = "configured.servicebus.windows.net"
                })
                .Build();

            var (builder, registry) = CreateBuilder(configuration);

            builder.UseAzureServiceBus("ServiceBusNamespace", new FakeTokenCredential());

            Assert.Single(registry.GetAll());
        }

        [Fact]
        public void WithRawNamespace_UsesStringDirectlyWhenNotInConfiguration()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());

            Assert.Single(registry.GetAll());
        }

        [Fact]
        public void RegistersAConnectionLifetimeHostedService()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());

            Assert.Single(builder.Services, s => s.ServiceType == typeof(IHostedService) && s.ImplementationInstance is AzureServiceBusConnectionLifetime);
        }

        [Fact]
        public void WithHealthCheckEnabled_RegistersHealthCheckWithClientFullyQualifiedNamespaceAndProductionPort()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                "sb://testnamespace.servicebus.windows.net/",
                new FakeTokenCredential(),
                enableHealthCheck: true);

            var healthCheck = GetRegisteredHealthCheck(builder.Services);
            Assert.Equal("testnamespace.servicebus.windows.net", healthCheck.Host);
            Assert.Equal(443, healthCheck.Port);
        }

        [Fact]
        public async Task WithNamespaceStartingWithLocalhost_DoesNotTreatTopologyCreatorAsEmulator()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus("localhost-prod.servicebus.windows.net", new FakeTokenCredential());

            await GetRegisteredTopologyCreator(builder.Services).CreateTopology([], CancellationToken.None);
        }
    }

    public class UseAzureServiceBusWithConnectionString
    {
        [Fact]
        public async Task WithEmulatorAndExplicitPort_ProbesConfiguredPortAndReportsHealthy()
        {
            using var tcpListener = TcpListener.Create(0);
            tcpListener.Start();
            var ephemeralPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                $"Endpoint=sb://localhost:{ephemeralPort};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;",
                enableHealthCheck: true);

            var healthCheck = GetRegisteredHealthCheck(builder.Services);
            var healthCheckResult = await healthCheck.CheckHealthAsync(new HealthCheckContext());

            Assert.Equal("localhost", healthCheck.Host);
            Assert.Equal(ephemeralPort, healthCheck.Port);
            Assert.Equal(HealthStatus.Healthy, healthCheckResult.Status);
        }

        [Fact]
        public void WithEmulatorAndNoExplicitPort_RegistersHealthCheckWithDefaultEmulatorPort()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;",
                enableHealthCheck: true);

            var healthCheck = GetRegisteredHealthCheck(builder.Services);
            Assert.Equal("localhost", healthCheck.Host);
            Assert.Equal(5672, healthCheck.Port);
        }

        [Fact]
        public void WithProductionConnectionStringAndNoExplicitPort_RegistersHealthCheckWithDefaultProductionPort()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                "Endpoint=sb://testnamespace.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP1=",
                enableHealthCheck: true);

            var healthCheck = GetRegisteredHealthCheck(builder.Services);
            Assert.Equal("testnamespace.servicebus.windows.net", healthCheck.Host);
            Assert.Equal(443, healthCheck.Port);
        }

        [Fact]
        public void WithProductionConnectionStringAndExplicitPort_RegistersHealthCheckWithExplicitPort()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                "Endpoint=sb://testnamespace.servicebus.windows.net:5671/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP1=",
                enableHealthCheck: true);

            var healthCheck = GetRegisteredHealthCheck(builder.Services);
            Assert.Equal("testnamespace.servicebus.windows.net", healthCheck.Host);
            Assert.Equal(5671, healthCheck.Port);
        }

        [Fact]
        public async Task WithEmulatorOnNonLoopbackHost_RegistersTopologyCreatorAsEmulator()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                "Endpoint=sb://servicebus-emulator;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                GetRegisteredTopologyCreator(builder.Services).CreateTopology([], CancellationToken.None));
        }

        [Fact]
        public async Task WithProductionNamespaceStartingWithLocalhost_DoesNotTreatTopologyCreatorAsEmulator()
        {
            var (builder, _) = CreateBuilder();

            builder.UseAzureServiceBus(
                "Endpoint=sb://localhost-prod.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP1=");

            await GetRegisteredTopologyCreator(builder.Services).CreateTopology([], CancellationToken.None);
        }
    }

    public class UseAzureServiceBusMultipleProviders
    {
        [Fact]
        public void SecondCallWithoutName_ThrowsInvalidOperationException()
        {
            var (builder, _) = CreateBuilder();
            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());

            Assert.Throws<InvalidOperationException>(() =>
                builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential()));
        }

        [Fact]
        public void SecondCallWithName_RegistersBothProviders()
        {
            var (builder, registry) = CreateBuilder();

            builder.UseAzureServiceBus("testnamespace.servicebus.windows.net", new FakeTokenCredential());
            builder.UseAzureServiceBus(
                "testnamespace.servicebus.windows.net",
                new FakeTokenCredential(),
                "Secondary");

            Assert.Equal(2, registry.GetAll().Count);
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

        public IMessageBusClient GetClient(string providerName)
        {
            throw new NotImplementedException();
        }

        public bool IsRegistered(string providerName)
        {
            return _transports.Any(t => string.Equals(t.Name, providerName, StringComparison.OrdinalIgnoreCase));
        }

        public IReadOnlyList<RegisteredTransport> GetAll()
        {
            return _transports;
        }
    }

    private sealed class FakeMessagingTopologyCreatorRegistry : IMessagingTopologyCreatorRegistry
    {
        public Dictionary<string, IMessagingTopologyCreator> Creators { get; } = [];

        public void Register(string providerName, IMessagingTopologyCreator creator)
        {
            Creators[providerName] = creator;
        }

        public IMessagingTopologyCreator? TryGetCreator(string providerName)
        {
            return Creators.GetValueOrDefault(providerName);
        }
    }

    private sealed class FakeEventTopologyCreatorRegistry : IEventTopologyCreatorRegistry
    {
        public void Register(string providerName, IEventTopologyCreator creator)
        {
        }

        public IEventTopologyCreator? TryGetCreator(string providerName)
        {
            return null;
        }
    }

    private sealed class FakeTokenCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            return new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1)));
        }
    }
}