using Flowly.Jobs.BackgroundServices;
using Flowly.MessageInfrastructure;
using Flowly.Jobs.Tests.Fakes;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Registration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Jobs.Tests.Registration;

public class RecurringJobHandlerRegistrationExtensionsTests
{
    private static IFlowlyBuilder BuildBuilder()
    {
        return BuildBuilderWithManifest().Builder;
    }

    private static (IFlowlyBuilder Builder, ProviderQueueManifest Manifest) BuildBuilderWithManifest(string providerName = "primary")
    {
        var services = new ServiceCollection();
        var registry = new FakeMessageBusClientRegistry(new FakeMessageBusClient(), providerName);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        var manifest = new ProviderQueueManifest(providerName, true, "Fake");
        services.AddSingleton(manifest);
        services.AddSingleton<IQueueRegistrar, QueueRegistrar>();
        var builder = new StubFlowlyBuilder(services);
        return (builder, manifest);
    }

    public class AddRecurringJob
    {
        [Fact]
        public void WithStreamOnlyPrimaryProvider_ThrowsDescriptiveError()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("streams", new FakeStreamOnlyClient(), null);
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            var builder = new StubFlowlyBuilder(services);

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddRecurringJob<SomeRecurringJob>());

            Assert.Contains("no primary provider", exception.Message);
            Assert.Contains("streams (message streaming)", exception.Message);
        }

        [Fact]
        public void WithStreamOnlyProviderRegisteredFirst_RegistersRecurringJobsQueueOnFirstQueueCapableProvider()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("streams", new FakeStreamOnlyClient(), null);
            registry.Register("queues", new FakeMessageBusClient(), null);
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            var streamsManifest = new ProviderQueueManifest("streams", false, "Fake");
            var queuesManifest = new ProviderQueueManifest("queues", true, "Fake");
            services.AddSingleton(streamsManifest);
            services.AddSingleton(queuesManifest);
            services.AddSingleton<IQueueRegistrar, QueueRegistrar>();
            var builder = new StubFlowlyBuilder(services);

            builder.AddRecurringJob<SomeRecurringJob>();

            Assert.Empty(streamsManifest.Queues);
            Assert.Contains(queuesManifest.Queues, q => q.QueueName == "flowlysys-recurring-jobs" && q.RequiresSession);
        }

        [Fact]
        public void RegistersHandlerAsScoped()
        {
            var builder = BuildBuilder();

            builder.AddRecurringJob<SomeRecurringJob>();

            var descriptor = builder.Services.FirstOrDefault(s => s.ServiceType == typeof(SomeRecurringJob));
            Assert.NotNull(descriptor);
            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        }

        [Fact]
        public void RegistersSettingsSingletonWithDescriptionCronAndHandlerTypeName()
        {
            var builder = BuildBuilder();

            builder.AddRecurringJob<SomeRecurringJob>();

            var settings = builder.Services
                .Where(s => s.ServiceType == typeof(RecurringJobHandlerBackgroundService<SomeRecurringJob>.RecurringJobSettings))
                .Select(s => (RecurringJobHandlerBackgroundService<SomeRecurringJob>.RecurringJobSettings)s.ImplementationInstance!)
                .Single();

            Assert.Equal("Runs every minute", settings.JobDescription);
            Assert.Equal("* * * * *", settings.CronExpression);
            Assert.Equal(nameof(SomeRecurringJob), settings.SessionName);
        }

        [Fact]
        public void RegistersRecurringJobBackgroundService()
        {
            var builder = BuildBuilder();

            builder.AddRecurringJob<SomeRecurringJob>();

            var descriptor = builder.Services.FirstOrDefault(s =>
                s.ImplementationType?.IsGenericType == true
                && s.ImplementationType.GetGenericTypeDefinition() == typeof(RecurringJobHandlerBackgroundService<>));
            Assert.NotNull(descriptor);
        }

        [Fact]
        public void WhenAStreamHasTheNameOfTheExecutionLane_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var builder = FakeQueueAndStreamFlowlyBuilder.WithProvider("in-memory");
            builder.AddMessageRecorder<ExecutionLaneNamedReading>();

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddRecurringJob<SomeRecurringJob>());

            Assert.Contains("'flowlysys-recurring-jobs' on provider 'in-memory'", exception.Message);
            Assert.Contains("as a queue by AddRecurringJob<SomeRecurringJob>() (execution lane)", exception.Message);
        }

        [Fact]
        public void RegistersRecurringJobsQueueOnPrimaryProviderManifest()
        {
            var (builder, manifest) = BuildBuilderWithManifest();

            builder.AddRecurringJob<SomeRecurringJob>();

            Assert.Contains(manifest.Queues, q => q.QueueName == "flowlysys-recurring-jobs" && q.RequiresSession);
        }

        [Fact]
        public void WithConfigurationInjectedConfigure_WiresResolvedSettings()
        {
            var services = new ServiceCollection();
            var registry = new FakeMessageBusClientRegistry(new FakeMessageBusClient(), "primary");
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            services.AddSingleton(new ProviderQueueManifest("primary", true, "Fake"));
            services.AddSingleton<IQueueRegistrar, QueueRegistrar>();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Jobs:Configured:Cron"] = "*/10 * * * *",
                    ["Jobs:Configured:Enabled"] = "false"
                })
                .Build();
            var builder = new StubFlowlyBuilder(services, configuration);

            builder.AddRecurringJob<ConfiguredRecurringJob>();

            var settings = builder.Services
                .Where(s => s.ServiceType == typeof(RecurringJobHandlerBackgroundService<ConfiguredRecurringJob>.RecurringJobSettings))
                .Select(s => (RecurringJobHandlerBackgroundService<ConfiguredRecurringJob>.RecurringJobSettings)s.ImplementationInstance!)
                .Single();

            Assert.Equal("*/10 * * * *", settings.CronExpression);
            Assert.Equal(TimeSpan.FromMinutes(45), settings.MaxRunDuration);
            Assert.Equal(TimeSpan.FromMinutes(20), settings.StartGracePeriod);
            Assert.False(settings.Enabled);
        }
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services, IConfiguration? configuration = null) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => configuration ?? new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    [RecurringJob("Runs every minute", "* * * * *")]
    private class SomeRecurringJob : RecurringJobHandler
    {
        public override Task Handle(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private class ConfiguredRecurringJob(IConfiguration configuration) : RecurringJobHandler
    {
        public override void Configure(RecurringJobHandlerOptions options)
        {
            options.CronExpression = configuration["Jobs:Configured:Cron"] ?? "0 * * * *";
            options.MaxRunDuration = TimeSpan.FromMinutes(45);
            options.StartGracePeriod = TimeSpan.FromMinutes(20);
            options.Enabled = !string.Equals(configuration["Jobs:Configured:Enabled"], "false", StringComparison.OrdinalIgnoreCase);
        }

        public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [QueueName("flowlysys-recurring-jobs")]
    private record ExecutionLaneNamedReading;
}
