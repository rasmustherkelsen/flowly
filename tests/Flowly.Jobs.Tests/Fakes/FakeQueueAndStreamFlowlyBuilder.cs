using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Registration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Jobs.Tests.Fakes;

internal sealed class FakeQueueAndStreamFlowlyBuilder : IFlowlyBuilder
{
    private FakeQueueAndStreamFlowlyBuilder(IServiceCollection services)
    {
        Services = services;
    }

    public IServiceCollection Services { get; }

    public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

    public ITopologyNameResolver TopologyNameResolver { get; } = new KebabCaseTopologyNameResolver();

    public static FakeQueueAndStreamFlowlyBuilder WithProvider(string providerName)
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, new FakeQueueAndStreamClient(), null);

        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new ProviderQueueManifest(providerName, true, "Fake"));
        services.AddSingleton<ITopologyNameResolver, KebabCaseTopologyNameResolver>();
        services.AddSingleton<IHandlerSettingsFactory, HandlerSettingsFactory>();
        services.AddSingleton<IQueueRegistrar, QueueRegistrar>();

        return new FakeQueueAndStreamFlowlyBuilder(services);
    }
}
