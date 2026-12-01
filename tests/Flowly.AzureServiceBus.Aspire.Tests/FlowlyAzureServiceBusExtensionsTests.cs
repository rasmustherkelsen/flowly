using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.AzureServiceBus.Aspire.Tests;

public class FlowlyAzureServiceBusExtensionsTests
{
    public class AddFlowly
    {
        [Fact]
        public async Task OnRealNamespace_KeepsConfiguredQueueTimeToLive()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            Assert.Equal(TimeSpan.FromDays(3), GetQueue(builder, "long-lived").DefaultMessageTimeToLive);
            Assert.Equal(TimeSpan.FromDays(1), GetQueue(builder, "default-lived").DefaultMessageTimeToLive);
        }

        [Fact]
        public async Task OnRealNamespace_KeepsConfiguredTopicTimeToLive()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            Assert.Equal(TimeSpan.FromDays(1), GetTopic(builder, "parcel-shipped").DefaultMessageTimeToLive);
        }

        [Fact]
        public async Task OnEmulator_CapsQueueTimeToLiveAtOneHour()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            Assert.Equal(TimeSpan.FromHours(1), GetQueue(builder, "long-lived").DefaultMessageTimeToLive);
            Assert.Equal(TimeSpan.FromHours(1), GetQueue(builder, "default-lived").DefaultMessageTimeToLive);
        }

        [Fact]
        public async Task OnEmulator_KeepsQueueTimeToLiveShorterThanOneHour()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            Assert.Equal(TimeSpan.FromMinutes(10), GetQueue(builder, "short-lived").DefaultMessageTimeToLive);
        }

        [Fact]
        public async Task OnEmulator_CapsTopicTimeToLiveAtOneHour()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            Assert.Equal(TimeSpan.FromHours(1), GetTopic(builder, "parcel-shipped").DefaultMessageTimeToLive);
        }

        [Fact]
        public async Task WithRunAsEmulatorCalledAfterAddFlowly_CapsQueueTimeToLiveAtOneHour()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            serviceBus.RunAsEmulator();
            await PublishBeforeStart(builder);

            Assert.Equal(TimeSpan.FromHours(1), GetQueue(builder, "long-lived").DefaultMessageTimeToLive);
        }

        [Fact]
        public async Task OnEmulator_WritesCappedTimeToLiveToEmulatorConfig()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            Assert.DoesNotContain("P3D", emulatorConfig);
            Assert.DoesNotContain("P1D", emulatorConfig);
            Assert.Contains("PT1H", emulatorConfig);
            Assert.Contains("PT10M", emulatorConfig);
        }

        [Fact]
        public async Task WithRunAsEmulatorCalledAfterAddFlowly_WritesCappedTimeToLiveToEmulatorConfig()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            serviceBus.RunAsEmulator();
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            Assert.DoesNotContain("P3D", emulatorConfig);
            Assert.DoesNotContain("P1D", emulatorConfig);
            Assert.Contains("PT1H", emulatorConfig);
        }
    }

    private static IDistributedApplicationBuilder CreateBuilder()
        => DistributedApplication.CreateBuilder(["--DcpPublisher:CliPath=dcp", "--DcpPublisher:DashboardPath=dashboard"]);

    private static IResourceBuilder<ProjectResource> AddTestProject(IDistributedApplicationBuilder builder)
        => builder.AddProject("test-service", FindTestProjectPath());

    private static string FindTestProjectPath()
    {
        const string projectFileName = "Flowly.AzureServiceBus.Aspire.Tests.csproj";
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, projectFileName)))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException($"{projectFileName} not found."), projectFileName);
    }

    private static async Task PublishBeforeStart(IDistributedApplicationBuilder builder)
    {
        await using var app = builder.Build();

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));
    }

    private static async Task<string> PublishBeforeStartAndGenerateEmulatorConfig(IDistributedApplicationBuilder builder, IResourceBuilder<AzureServiceBusResource> serviceBus)
    {
        await using var app = builder.Build();

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));

        var emulatorFiles = await serviceBus.Resource.Annotations
            .OfType<ContainerFileSystemCallbackAnnotation>()
            .Single()
            .Callback(new ContainerFileSystemCallbackContext { Services = app.Services, Model = serviceBus.Resource }, CancellationToken.None);

        return ((ContainerFile)emulatorFiles.Single()).Contents!;
    }

    private static AzureServiceBusQueueResource GetQueue(IDistributedApplicationBuilder builder, string queueName)
        => builder.Resources.OfType<AzureServiceBusQueueResource>().Single(q => q.Name == queueName);

    private static AzureServiceBusTopicResource GetTopic(IDistributedApplicationBuilder builder, string topicName)
        => builder.Resources.OfType<AzureServiceBusTopicResource>().Single(t => t.Name == topicName);
}
