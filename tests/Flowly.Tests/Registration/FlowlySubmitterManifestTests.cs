using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Events.Registration;
using Flowly.MessageInfrastructure.Receivers;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Tests.Fakes;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Tests.Registration;

public class FlowlySubmitterManifestTests
{
    private static IFlowlyBuilder CreateBuilder(string providerName = "primary")
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, new FakeEventCapableClient(), null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton(new ProviderQueueManifest(providerName, true, "Stub"));
        return new StubFlowlyBuilder(services);
    }

    private static FlowlySubmitterManifest GetManifest(IFlowlyBuilder builder) =>
        builder.Services
            .Where(s => s.ImplementationInstance is FlowlySubmitterManifest)
            .Select(s => (FlowlySubmitterManifest)s.ImplementationInstance!)
            .Single();

    public class AddMessageSubmitter
    {
        [Fact]
        public void RegistersMessageSubmitter_AddsEntryToManifest()
        {
            var builder = CreateBuilder();

            builder.AddMessageSubmitter<OrderPlaced>();

            var manifest = GetManifest(builder);
            Assert.Single(manifest.Submitters);
            Assert.Equal(typeof(OrderPlaced), manifest.Submitters[0].MessageType);
            Assert.Equal(SubmitterKind.Message, manifest.Submitters[0].Kind);
            Assert.Equal("order-placed", manifest.Submitters[0].QueueOrTopicName);
        }

        [Fact]
        public void RegisteringSameTypeTwice_DoesNotAddDuplicate()
        {
            var builder = CreateBuilder();

            builder.AddMessageSubmitter<OrderPlaced>();
            builder.AddMessageSubmitter<OrderPlaced>();

            var manifest = GetManifest(builder);
            Assert.Single(manifest.Submitters);
        }

        [Fact]
        public void RegisteringDifferentTypes_AddsMultipleEntries()
        {
            var builder = CreateBuilder();

            builder.AddMessageSubmitter<OrderPlaced>();
            builder.AddMessageSubmitter<OrderShipped>();

            var manifest = GetManifest(builder);
            Assert.Equal(2, manifest.Submitters.Count);
        }
    }

    public class AddEventSubmitter
    {
        [Fact]
        public void RegistersEventSubmitter_AddsEventEntryToManifest()
        {
            var builder = CreateBuilder();

            builder.AddEventSubmitter<OrderPlaced>();

            var manifest = GetManifest(builder);
            Assert.Single(manifest.Submitters);
            Assert.Equal(typeof(OrderPlaced), manifest.Submitters[0].MessageType);
            Assert.Equal(SubmitterKind.Event, manifest.Submitters[0].Kind);
        }
    }

    public class Add
    {
        [Theory]
        [InlineData(SubmitterKind.Message)]
        [InlineData(SubmitterKind.Event)]
        [InlineData(SubmitterKind.Call)]
        [InlineData(SubmitterKind.Job)]
        public void WithAnotherKindAfterAStreamSubmitterOfTheSameType_ReplacesTheStreamSubmitter(SubmitterKind submitterKind)
        {
            var flowlySubmitterManifest = new FlowlySubmitterManifest();
            var registration = new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", submitterKind);

            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed-stream", SubmitterKind.Stream));
            flowlySubmitterManifest.Add(registration);

            Assert.Equal(registration, Assert.Single(flowlySubmitterManifest.Submitters));
        }

        [Theory]
        [InlineData(SubmitterKind.Message)]
        [InlineData(SubmitterKind.Event)]
        [InlineData(SubmitterKind.Call)]
        [InlineData(SubmitterKind.Job)]
        public void WithAStreamSubmitterAfterAnotherKindOfTheSameType_KeepsTheOtherKind(SubmitterKind submitterKind)
        {
            var flowlySubmitterManifest = new FlowlySubmitterManifest();
            var registration = new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", submitterKind);

            flowlySubmitterManifest.Add(registration);
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed-stream", SubmitterKind.Stream));

            Assert.Equal(registration, Assert.Single(flowlySubmitterManifest.Submitters));
        }

        [Fact]
        public void WithTwoStreamSubmittersOfTheSameType_KeepsTheFirst()
        {
            var flowlySubmitterManifest = new FlowlySubmitterManifest();

            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "first", SubmitterKind.Stream));
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "second", SubmitterKind.Stream));

            Assert.Equal("first", Assert.Single(flowlySubmitterManifest.Submitters).QueueOrTopicName);
        }

        [Fact]
        public void WithTwoNonStreamSubmittersOfTheSameType_KeepsTheFirst()
        {
            var flowlySubmitterManifest = new FlowlySubmitterManifest();

            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Event));
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Message));

            Assert.Equal(SubmitterKind.Event, Assert.Single(flowlySubmitterManifest.Submitters).Kind);
        }

        [Fact]
        public void WhenReplacingAStreamSubmitter_AppendsTheReplacementAfterTheEntriesAddedBeforeIt()
        {
            var flowlySubmitterManifest = new FlowlySubmitterManifest();

            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed-stream", SubmitterKind.Stream));
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderShipped), "order-shipped", SubmitterKind.Message));
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Event));

            Assert.Equal(
                [(typeof(OrderShipped), SubmitterKind.Message), (typeof(OrderPlaced), SubmitterKind.Event)],
                flowlySubmitterManifest.Submitters.Select(submitter => (submitter.MessageType, submitter.Kind)));
        }

        [Fact]
        public void WhenReplacingAStreamSubmitter_LeavesOtherTypesUntouched()
        {
            var flowlySubmitterManifest = new FlowlySubmitterManifest();

            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderShipped), "order-shipped", SubmitterKind.Stream));
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Stream));
            flowlySubmitterManifest.Add(new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Event));

            Assert.Equal(
                [(typeof(OrderShipped), SubmitterKind.Stream), (typeof(OrderPlaced), SubmitterKind.Event)],
                flowlySubmitterManifest.Submitters.Select(submitter => (submitter.MessageType, submitter.Kind)));
        }
    }

    public class GetOrCreate
    {
        [Fact]
        public void WhenNotRegistered_CreatesAndRegistersNewManifest()
        {
            var services = new ServiceCollection();

            var manifest = FlowlySubmitterManifest.GetOrCreate(services);

            Assert.NotNull(manifest);
            Assert.Single(services, s => s.ImplementationInstance is FlowlySubmitterManifest);
        }

        [Fact]
        public void WhenAlreadyRegistered_ReturnsSameInstance()
        {
            var services = new ServiceCollection();
            var first = FlowlySubmitterManifest.GetOrCreate(services);

            var second = FlowlySubmitterManifest.GetOrCreate(services);

            Assert.Same(first, second);
        }
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private record OrderPlaced;
    private record OrderShipped;
}
