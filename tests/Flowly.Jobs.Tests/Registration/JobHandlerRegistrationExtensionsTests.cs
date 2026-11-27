using Flowly.Jobs.Tests.Fakes;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Registration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Flowly.Jobs.Tests.Registration;

public class JobHandlerRegistrationExtensionsTests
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
        services.AddSingleton<ITopologyNameResolver, KebabCaseTopologyNameResolver>();
        services.AddSingleton<IHandlerSettingsFactory, HandlerSettingsFactory>();
        services.AddSingleton<IQueueRegistrar, QueueRegistrar>();
        var builder = new StubFlowlyBuilder(services);
        return (builder, manifest);
    }

    public class AddJobHandler
    {
        [Fact]
        public void RegistersHandlerAsScoped()
        {
            var builder = BuildBuilder();

            builder.AddJobHandler<SomeJobMessage, SomeJobHandler>();

            var descriptor = builder.Services.Single(s => s.ServiceType == typeof(JobHandler<SomeJobMessage>));
            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        }

        [Fact]
        public void RegistersJobHandlerMappingAsScoped()
        {
            var builder = BuildBuilder();

            builder.AddJobHandler<SomeJobMessage, SomeJobHandler>();

            var descriptor = builder.Services.FirstOrDefault(s => s.ServiceType == typeof(JobHandler<SomeJobMessage>));
            Assert.NotNull(descriptor);
            Assert.Equal(typeof(SomeJobHandler), descriptor.ImplementationType);
            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        }

        [Fact]
        public void RegistersHandlerSettingsWithReadAndDeleteFalse()
        {
            var builder = BuildBuilder();

            builder.AddJobHandler<SomeJobMessage, SomeJobHandler>();

            var settings = builder.Services
                .Where(s => s.ServiceType == typeof(IHandlerSettings<SomeJobMessage>))
                .Select(s => (IHandlerSettings<SomeJobMessage>)s.ImplementationInstance!)
                .Single();

            Assert.False(settings.ReadAndDelete);
            Assert.Equal(nameof(SomeJobHandler), settings.HandlerName);
        }

        [Fact]
        public void RegistersBackgroundService()
        {
            var builder = BuildBuilder();

            builder.AddJobHandler<SomeJobMessage, SomeJobHandler>();

            var descriptor = builder.Services.FirstOrDefault(s =>
                s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(MessageProcessingBackgroundService<SomeJobMessage>));
            Assert.NotNull(descriptor);
        }

        [Fact]
        public void AddsQueueRegistrationToPrimaryProviderManifest()
        {
            var (builder, manifest) = BuildBuilderWithManifest();

            builder.AddJobHandler<SomeJobMessage, SomeJobHandler>();

            Assert.Single(manifest.Queues);
            Assert.Equal("some-job", manifest.Queues[0].QueueName);
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public void WithProviderAffinity_MatchesTheRegisteredProviderNameIgnoringCase(string registeredProviderName)
        {
            var (builder, manifest) = BuildBuilderWithManifest(registeredProviderName);

            builder.AddJobHandler<SecondaryJobMessage, SecondaryJobHandler>();

            var settings = builder.Services.Select(s => s.ImplementationInstance).OfType<IHandlerSettings<SecondaryJobMessage>>().Single();
            Assert.Equal(registeredProviderName, settings.ProviderName);
            Assert.Equal("secondary-job", Assert.Single(manifest.Queues).QueueName);
        }

        [Fact]
        public void AfterMessageStreamHandlerForTheSameType_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var builder = FakeQueueAndStreamFlowlyBuilder.WithProvider("in-memory");
            builder.AddMessageStreamHandler<SomeJobMessage, SomeJobStreamHandler>();

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddJobHandler<SomeJobMessage, SomeJobHandler>());

            Assert.Contains("'some-job' on provider 'in-memory'", exception.Message);
            Assert.Contains("as a message stream by AddMessageStreamHandler<SomeJobMessage, SomeJobStreamHandler>()", exception.Message);
            Assert.Contains("as a queue by handler SomeJobHandler for SomeJobMessage", exception.Message);
        }

        [Fact]
        public void ReturnsSameBuilderInstance()
        {
            var builder = BuildBuilder();

            var result = builder.AddJobHandler<SomeJobMessage, SomeJobHandler>();

            Assert.Same(builder, result);
        }
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private record SomeJobMessage : IJobMessage
    {
        public string Description => "desc";
        public string JobTypeName => "SomeJob";
    }

    private class SomeJobHandler : JobHandler<SomeJobMessage>
    {
        public override Task Handle(IJobMessageContext<SomeJobMessage> messageContext)
        {
            return Task.CompletedTask;
        }
    }

    private class SomeJobStreamHandler : MessageStreamHandler<SomeJobMessage>
    {
        public override void Configure(MessageStreamHandlerOptions options) => options.StartPosition = StartPosition.First();

        public override Task Handle(IMessageStreamContext<SomeJobMessage> messageContext) => Task.CompletedTask;
    }

    [ProviderAffinity("Secondary")]
    private record SecondaryJobMessage : IJobMessage
    {
        public string Description => "secondary description";
        public string JobTypeName => "SecondaryJob";
    }

    private class SecondaryJobHandler : JobHandler<SecondaryJobMessage>
    {
        public override Task Handle(IJobMessageContext<SecondaryJobMessage> messageContext) => Task.CompletedTask;
    }
}
