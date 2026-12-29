using System.Text.Json;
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
        public async Task OnRealNamespace_RegistersReplyQueueWithoutPropertyOverrides()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            var replyQueue = GetQueue(builder, "ping-call-reply-caller");
            Assert.Null(replyQueue.DefaultMessageTimeToLive);
            Assert.Null(replyQueue.DeadLetteringOnMessageExpiration);
            Assert.Null(replyQueue.LockDuration);
            Assert.Null(replyQueue.RequiresSession);
            Assert.Null(replyQueue.MaxDeliveryCount);

            var callQueue = GetQueue(builder, "ping-call");
            Assert.Equal(TimeSpan.FromDays(1), callQueue.DefaultMessageTimeToLive);
            Assert.Equal(true, callQueue.DeadLetteringOnMessageExpiration);
            Assert.Equal(TimeSpan.FromMinutes(5), callQueue.LockDuration);
        }

        [Fact]
        public async Task OnEmulator_RegistersReplyQueueWithoutFlowlyOverrides()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            var replyQueue = GetQueue(builder, "ping-call-reply-caller");
            Assert.Null(replyQueue.DefaultMessageTimeToLive);
            Assert.Null(replyQueue.DeadLetteringOnMessageExpiration);
            Assert.Null(replyQueue.LockDuration);
            Assert.Null(replyQueue.RequiresSession);

            using var document = JsonDocument.Parse(emulatorConfig);
            var replyQueueJson = GetEmulatorQueue(document, "ping-call-reply-caller");
            var properties = replyQueueJson.GetProperty("Properties");
            Assert.False(properties.TryGetProperty("DeadLetteringOnMessageExpiration", out var dlq) && dlq.GetBoolean());
            Assert.False(properties.TryGetProperty("LockDuration", out var lockDuration) && lockDuration.GetString() == "PT5M");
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
        public async Task OnRealNamespace_ConfiguresSubscriptionProperties()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            await PublishBeforeStart(builder);

            var subscription = GetSubscription(builder, "parcel-shipped", "parcel-shipped-handler");
            Assert.Equal(TimeSpan.FromDays(1), subscription.DefaultMessageTimeToLive);
            Assert.Equal(true, subscription.DeadLetteringOnMessageExpiration);
            Assert.Equal(TimeSpan.FromMinutes(5), subscription.LockDuration);
            Assert.Equal(10, subscription.MaxDeliveryCount);
        }

        [Fact]
        public void OnRealNamespace_EmitsTargetedSqlFilterRuleInBicepForEachSubscription()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            serviceBus.AddFlowly(AddTestProject(builder, "edge-service"), TestServiceConfiguration.EdgeCasesProviderName);

            var bicep = serviceBus.Resource.GetBicepTemplateString();

            Assert.Contains("Microsoft.ServiceBus/namespaces/topics/subscriptions/rules@2024-01-01", bicep);
            Assert.Contains("filterType: 'SqlFilter'", bicep);
            Assert.Contains("(NOT EXISTS([flowly-target-subscription])) OR [flowly-target-subscription] = \\'parcel-shipped-handler\\'", bicep);
            Assert.Contains("(NOT EXISTS([flowly-target-subscription])) OR [flowly-target-subscription] = \\'billing-handler\\'", bicep);
            Assert.Contains("(NOT EXISTS([flowly-target-subscription])) OR [flowly-target-subscription] = \\'billing_notify-handler\\'", bicep);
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
        public async Task OnEmulator_CapsSubscriptionTimeToLiveAtOneHourInResourceAndEmulatorConfig()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            Assert.Equal(TimeSpan.FromHours(1), GetSubscription(builder, "parcel-shipped", "parcel-shipped-handler").DefaultMessageTimeToLive);

            using var document = JsonDocument.Parse(emulatorConfig);
            var subscriptionJson = GetEmulatorSubscription(document, "parcel-shipped", "parcel-shipped-handler");
            var properties = subscriptionJson.GetProperty("Properties");
            Assert.Equal("PT1H", properties.GetProperty("DefaultMessageTimeToLive").GetString());
            Assert.True(properties.GetProperty("DeadLetteringOnMessageExpiration").GetBoolean());
            Assert.Equal("PT5M", properties.GetProperty("LockDuration").GetString());
            Assert.Equal(10, properties.GetProperty("MaxDeliveryCount").GetInt32());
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
        public async Task WithRunAsEmulatorCalledAfterAddFlowly_CapsSubscriptionTimeToLiveAtOneHourInResourceAndEmulatorConfig()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            serviceBus.RunAsEmulator();
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            Assert.Equal(TimeSpan.FromHours(1), GetSubscription(builder, "parcel-shipped", "parcel-shipped-handler").DefaultMessageTimeToLive);

            using var document = JsonDocument.Parse(emulatorConfig);
            var subscriptionJson = GetEmulatorSubscription(document, "parcel-shipped", "parcel-shipped-handler");
            Assert.Equal("PT1H", subscriptionJson.GetProperty("Properties").GetProperty("DefaultMessageTimeToLive").GetString());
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

        [Fact]
        public async Task OnEmulator_WritesTargetedSqlFilterRuleToEmulatorConfigForEachSubscription()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus").RunAsEmulator();

            serviceBus.AddFlowly(AddTestProject(builder));
            serviceBus.AddFlowly(AddTestProject(builder, "edge-service"), TestServiceConfiguration.EdgeCasesProviderName);
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            using var document = JsonDocument.Parse(emulatorConfig);
            AssertEmulatorSubscriptionHasTargetedSqlRule(document, "parcel-shipped", "parcel-shipped-handler");
            AssertEmulatorSubscriptionHasTargetedSqlRule(document, "order-placed", "billing-handler");
            AssertEmulatorSubscriptionHasTargetedSqlRule(document, "payment-received", "billing-handler");
            AssertEmulatorSubscriptionHasTargetedSqlRule(document, "events.order_placed", "billing_notify-handler");
        }

        [Fact]
        public async Task WithRunAsEmulatorCalledAfterAddFlowly_WritesTargetedSqlFilterRuleToEmulatorConfig()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder));
            serviceBus.RunAsEmulator();
            var emulatorConfig = await PublishBeforeStartAndGenerateEmulatorConfig(builder, serviceBus);

            using var document = JsonDocument.Parse(emulatorConfig);
            AssertEmulatorSubscriptionHasTargetedSqlRule(document, "parcel-shipped", "parcel-shipped-handler");
        }

        [Fact]
        public void WhenCalledMultipleTimesAcrossProjects_DeduplicatesQueuesTopicsAndSubscriptions()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus
                .AddFlowly(AddTestProject(builder, "service-a"))
                .AddFlowly(AddTestProject(builder, "service-b"))
                .AddFlowly(AddTestProject(builder, "edge-a"), TestServiceConfiguration.EdgeCasesProviderName)
                .AddFlowly(AddTestProject(builder, "edge-b"), TestServiceConfiguration.EdgeCasesProviderName);

            var queues = builder.Resources.OfType<AzureServiceBusQueueResource>().ToList();
            var topics = builder.Resources.OfType<AzureServiceBusTopicResource>().ToList();
            var subscriptions = builder.Resources.OfType<AzureServiceBusSubscriptionResource>().ToList();

            Assert.Single(queues, q => q.QueueName == "long-lived");
            Assert.Single(queues, q => q.QueueName == "orders.created");
            Assert.Single(topics, t => t.TopicName == "parcel-shipped");
            Assert.Single(topics, t => t.TopicName == "events.order_placed");
            Assert.Single(subscriptions, s => s.Parent.TopicName == "parcel-shipped" && s.SubscriptionName == "parcel-shipped-handler");
            Assert.Single(subscriptions, s => s.Parent.TopicName == "events.order_placed" && s.SubscriptionName == "billing_notify-handler");
        }

        [Fact]
        public void WithSameSubscriptionNameOnDifferentTopics_RegistersBothWithExactSubscriptionNamePreserved()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder), TestServiceConfiguration.EdgeCasesProviderName);

            var orderSubscription = GetSubscription(builder, "order-placed", "billing-handler");
            var paymentSubscription = GetSubscription(builder, "payment-received", "billing-handler");

            Assert.Equal("billing-handler", orderSubscription.SubscriptionName);
            Assert.Equal("billing-handler", paymentSubscription.SubscriptionName);
            Assert.NotEqual(orderSubscription.Name, paymentSubscription.Name, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void WithDotsUnderscoresCollisionsAndOverlongEntityNames_SanitizesResourceNamesAndPreservesServiceBusNames()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder), TestServiceConfiguration.EdgeCasesProviderName);

            var dottedQueue = GetQueueByEntityName(builder, "orders.created");
            var collidingQueue = GetQueueByEntityName(builder, "shared-entity");
            var overlongQueue = GetQueueByEntityName(builder, TestServiceConfiguration.LongQueueName);
            var collidingTopic = GetTopicByEntityName(builder, "shared-entity");
            var dottedTopic = GetTopicByEntityName(builder, "events.order_placed");
            var underscoredSubscription = GetSubscription(builder, "events.order_placed", "billing_notify-handler");

            Assert.Equal("orders.created", dottedQueue.QueueName);
            Assert.Equal("orders-created", dottedQueue.Name);
            Assert.Equal(TestServiceConfiguration.LongQueueName, overlongQueue.QueueName);
            Assert.True(overlongQueue.Name.Length <= 64);
            Assert.NotEqual(collidingQueue.Name, collidingTopic.Name, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("events.order_placed", dottedTopic.TopicName);
            Assert.Equal("billing_notify-handler", underscoredSubscription.SubscriptionName);
        }

        [Fact]
        public void WithPublisherOnlyEventSubmitter_RegistersTopicWithNoSubscriptions()
        {
            var builder = CreateBuilder();
            var serviceBus = builder.AddAzureServiceBus("service-bus");

            serviceBus.AddFlowly(AddTestProject(builder), TestServiceConfiguration.EdgeCasesProviderName);

            var topic = GetTopicByEntityName(builder, "invoice-issued");
            var subscriptionsForTopic = builder.Resources
                .OfType<AzureServiceBusSubscriptionResource>()
                .Where(s => s.Parent == topic)
                .ToList();

            Assert.Equal("invoice-issued", topic.TopicName);
            Assert.Empty(subscriptionsForTopic);
        }
    }

    private static IDistributedApplicationBuilder CreateBuilder()
        => DistributedApplication.CreateBuilder(["--DcpPublisher:CliPath=dcp", "--DcpPublisher:DashboardPath=dashboard"]);

    private static IResourceBuilder<ProjectResource> AddTestProject(IDistributedApplicationBuilder builder, string projectName = "test-service")
        => builder.AddProject(projectName, FindTestProjectPath());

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

    private static AzureServiceBusQueueResource GetQueueByEntityName(IDistributedApplicationBuilder builder, string queueName)
        => builder.Resources.OfType<AzureServiceBusQueueResource>().Single(q => q.QueueName == queueName);

    private static AzureServiceBusTopicResource GetTopic(IDistributedApplicationBuilder builder, string topicName)
        => builder.Resources.OfType<AzureServiceBusTopicResource>().Single(t => t.Name == topicName);

    private static AzureServiceBusTopicResource GetTopicByEntityName(IDistributedApplicationBuilder builder, string topicName)
        => builder.Resources.OfType<AzureServiceBusTopicResource>().Single(t => t.TopicName == topicName);

    private static AzureServiceBusSubscriptionResource GetSubscription(IDistributedApplicationBuilder builder, string topicName, string subscriptionName)
        => builder.Resources
            .OfType<AzureServiceBusSubscriptionResource>()
            .Single(s => s.Parent.TopicName == topicName && s.SubscriptionName == subscriptionName);

    private static JsonElement GetEmulatorQueue(JsonDocument document, string queueName)
        => document.RootElement
            .GetProperty("UserConfig")
            .GetProperty("Namespaces")[0]
            .GetProperty("Queues")
            .EnumerateArray()
            .Single(q => q.GetProperty("Name").GetString() == queueName);

    private static JsonElement GetEmulatorSubscription(JsonDocument document, string topicName, string subscriptionName)
    {
        var topics = document.RootElement
            .GetProperty("UserConfig")
            .GetProperty("Namespaces")[0]
            .GetProperty("Topics")
            .EnumerateArray();

        var topic = topics.Single(t => t.GetProperty("Name").GetString() == topicName);

        return topic
            .GetProperty("Subscriptions")
            .EnumerateArray()
            .Single(s => s.GetProperty("Name").GetString() == subscriptionName);
    }

    private static void AssertEmulatorSubscriptionHasTargetedSqlRule(JsonDocument document, string topicName, string subscriptionName)
    {
        var subscription = GetEmulatorSubscription(document, topicName, subscriptionName);
        var rules = subscription.GetProperty("Rules");
        Assert.Equal(1, rules.GetArrayLength());

        var rule = rules[0];
        Assert.Equal("$Default", rule.GetProperty("Name").GetString());

        var properties = rule.GetProperty("Properties");
        Assert.Equal("Sql", properties.GetProperty("FilterType").GetString());
        Assert.Equal(
            $"(NOT EXISTS([flowly-target-subscription])) OR [flowly-target-subscription] = '{subscriptionName}'",
            properties.GetProperty("SqlFilter").GetProperty("SqlExpression").GetString());
    }
}
