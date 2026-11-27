using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Registration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Tests.Fakes;

internal sealed class FakeQueueAndStreamFlowlyBuilder : IFlowlyBuilder
{
    private FakeQueueAndStreamFlowlyBuilder(IServiceCollection services)
    {
        Services = services;
    }

    public IServiceCollection Services { get; }

    public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

    public ITopologyNameResolver TopologyNameResolver { get; } = new KebabCaseTopologyNameResolver();

    public static FakeQueueAndStreamFlowlyBuilder WithProviders(params string[] providerNames)
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();

        foreach (var providerName in providerNames)
        {
            registry.Register(providerName, new FakeQueueAndPartitionedStreamClient(), null);
            services.AddSingleton(new ProviderQueueManifest(providerName, registry.PrimaryProviderName == providerName, "Fake"));
        }

        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new FlowlyOptions { InstanceName = "sender" });
        services.AddSingleton<ITopologyNameResolver, KebabCaseTopologyNameResolver>();
        services.AddSingleton<IHandlerSettingsFactory, HandlerSettingsFactory>();
        services.AddSingleton<IQueueRegistrar, QueueRegistrar>();

        return new FakeQueueAndStreamFlowlyBuilder(services);
    }
}
