using System.Security.Claims;
using Flowly.Jobs.Senders;
using Flowly.Jobs.Tests.Fakes;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.Senders;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Jobs.Tests.Registration;

public class SubmitterRegistrationExtensionsTests
{
    public class AddJobSubmitter
    {
        [Fact]
        public void WithQueueProvider_RegistersJobSubmitterForMessageType()
        {
            var builder = CreateBuilder(new FakeMessageBusClient());

            builder.AddJobSubmitter<SomeJobMessage>();

            Assert.Contains(builder.Services, s => s.ServiceType == typeof(IJobSubmitter<SomeJobMessage>));
        }

        [Fact]
        public async Task RegisteredJobSubmitterSendsToResolvedQueueNameOnResolvedProvider()
        {
            var client = new FakeMessageBusClient();
            var builder = CreateBuilder(client);
            builder.Services.AddSingleton<IMessageSender>(new FakeMessageSender());
            builder.Services.AddSingleton<ISendStepRunner>(SendStepRunner.None);

            builder.AddJobSubmitter<SomeJobMessage>();

            using var serviceProvider = builder.Services.BuildServiceProvider();
            await serviceProvider.GetRequiredService<IJobSubmitter<SomeJobMessage>>().SubmitJob(new SomeJobMessage());
            Assert.Equal(["some-job"], client.CreatedSenders);
        }

        [Fact]
        public async Task RegisteredJobSubmitterUsesTheRegisteredJobSubmitterIdentity()
        {
            var client = new FakeMessageBusClient();
            var builder = CreateBuilder(client);
            builder.Services.AddSingleton<IMessageSender>(new FakeMessageSender());
            builder.Services.AddSingleton<ISendStepRunner>(SendStepRunner.None);
            var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "test"));

            builder.AddJobSubmitter<SomeJobMessage>().AddJobSubmitterIdentity(_ => user);

            using var serviceProvider = builder.Services.BuildServiceProvider();
            await serviceProvider.GetRequiredService<IJobSubmitter<SomeJobMessage>>().SubmitJob(new SomeJobMessage());
            Assert.Equal("user-1", Assert.Single(client.GetSender("some-job").SentMessages).Properties.SubmittedBy);
        }

        [Fact]
        public async Task RegisteredJobSubmitterRunsStepsFromTheContainer()
        {
            var client = new FakeMessageBusClient();
            var builder = CreateBuilder(client);
            builder.Services.AddSingleton<IMessageSender>(new FakeMessageSender());
            builder.Services.AddSingleton<ISendStepRunner>(new SendStepRunner(
                [new SendStepRegistration(typeof(RejectingStep), SendStepRegistration.ResolveFilterType(typeof(RejectingStep)))],
                builder.Services.AddScoped<RejectingStep>().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()));

            builder.AddJobSubmitter<SomeJobMessage>();

            using var serviceProvider = builder.Services.BuildServiceProvider();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => serviceProvider.GetRequiredService<IJobSubmitter<SomeJobMessage>>().SubmitJob(new SomeJobMessage()));
            Assert.Empty(client.CreatedSenders);
        }

        [Theory]
        [InlineData("Secondary")]
        [InlineData("secondary")]
        public async Task WithProviderAffinity_MatchesTheRegisteredProviderNameIgnoringCase(string registeredProviderName)
        {
            var client = new FakeMessageBusClient();
            var builder = CreateBuilder(client, registeredProviderName);
            builder.Services.AddSingleton<IMessageSender>(new FakeMessageSender());
            builder.Services.AddSingleton<ISendStepRunner>(SendStepRunner.None);

            builder.AddJobSubmitter<SecondaryJobMessage>();

            using var serviceProvider = builder.Services.BuildServiceProvider();
            await serviceProvider.GetRequiredService<IJobSubmitter<SecondaryJobMessage>>().SubmitJob(new SecondaryJobMessage());
            Assert.Equal(["secondary-job"], client.CreatedSenders);
        }

        [Fact]
        public void AfterMessageRecorderForTheSameType_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var builder = FakeQueueAndStreamFlowlyBuilder.WithProvider("in-memory");
            builder.AddMessageRecorder<SomeJobMessage>();

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddJobSubmitter<SomeJobMessage>());

            Assert.Contains("'some-job' on provider 'in-memory'", exception.Message);
            Assert.Contains("as a message stream by AddMessageRecorder<SomeJobMessage>()", exception.Message);
            Assert.Contains("as a queue by AddJobSubmitter<SomeJobMessage>()", exception.Message);
        }

        [Fact]
        public void BeforeMessageRecorderForTheSameType_MakesTheRecorderThrow()
        {
            var builder = FakeQueueAndStreamFlowlyBuilder.WithProvider("in-memory");
            builder.AddJobSubmitter<SomeJobMessage>();

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddMessageRecorder<SomeJobMessage>());

            Assert.Contains("as a message stream by AddMessageRecorder<SomeJobMessage>()", exception.Message);
            Assert.Contains("as a queue by AddJobSubmitter<SomeJobMessage>()", exception.Message);
        }

        [Fact]
        public async Task RegisteredJobSubmitterUsesSubmitterInstrumentationFromTheContainer()
        {
            var builder = CreateBuilder(new FakeMessageBusClient());
            builder.Services.AddSingleton<IMessageSender>(new FakeMessageSender());
            builder.Services.AddSingleton<ISendStepRunner>(SendStepRunner.None);

            builder.AddJobSubmitter<SomeJobMessage>();

            using var serviceProvider = builder.Services.BuildServiceProvider();
            await serviceProvider.GetRequiredService<IJobSubmitter<SomeJobMessage>>().SubmitJob(new SomeJobMessage());
            var fakeSubmitterInstrumentation = (FakeSubmitterInstrumentation)serviceProvider.GetRequiredService<ISubmitterInstrumentation>();
            Assert.Equal("some-job", Assert.Single(fakeSubmitterInstrumentation.Started).QueueName);
        }

        [Fact]
        public void WithStreamOnlyProvider_ThrowsDescriptiveError()
        {
            var builder = CreateBuilder(new FakeStreamOnlyClient());

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddJobSubmitter<SomeJobMessage>());

            Assert.Contains("requires a provider that supports queue-based messaging", exception.Message);
            Assert.Contains("primary (message streaming)", exception.Message);
        }
    }

    private static IFlowlyBuilder CreateBuilder(ITransportClient client, string providerName = "primary")
    {
        var services = new ServiceCollection();
        var registry = new MessageBusClientRegistry();
        registry.Register(providerName, client, null);
        services.AddSingleton<IMessageBusClientRegistry>(registry);
        services.AddSingleton<ISubmitterInstrumentation>(new FakeSubmitterInstrumentation());

        return new StubFlowlyBuilder(services);
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private sealed class RejectingStep : SendStep
    {
        public override Task Handle(SendStepContext<object> context, SendStepDelegate next)
            => throw new UnauthorizedAccessException("rejected");
    }

    private record SomeJobMessage : IJobMessage
    {
        public string Description => "some description";
        public string JobTypeName => "SomeJob";
    }

    [ProviderAffinity("Secondary")]
    private record SecondaryJobMessage : IJobMessage
    {
        public string Description => "secondary description";
        public string JobTypeName => "SecondaryJob";
    }
}
