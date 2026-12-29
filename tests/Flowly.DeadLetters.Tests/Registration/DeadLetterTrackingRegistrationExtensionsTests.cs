using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.MessageHandlers;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Telemetry;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.MessageInfrastructure.DeadLetters;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Flowly.DeadLetters.Tests.Registration;

public class DeadLetterTrackingRegistrationExtensionsTests
{
    public class AddDeadLetterTracking
    {
        [Fact]
        public void RegistersDeadLetterCleanupInstrumentation()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.NotNull(services.BuildServiceProvider().GetRequiredService<IDeadLetterCleanupInstrumentation>());
        }

        [Fact]
        public void RegistersDeadLetterCleanupBackgroundService()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ImplementationType == typeof(DeadLetterCleanupBackgroundService)));
        }

        [Fact]
        public void RegistersDeadLetterMetricsBackgroundService()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ImplementationType == typeof(DeadLetterMetricsBackgroundService)));
        }

        [Fact]
        public void RegistersDeadLetterIngestionHealthBackgroundService()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ImplementationType == typeof(DeadLetterIngestionHealthBackgroundService)));
        }

        [Fact]
        public void RegistersDeadLetterBatchIngestor()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ServiceType == typeof(IDeadLetterBatchIngestor)));
        }

        [Fact]
        public void RegistersDeadLetterIngestionHealthChecker()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ServiceType == typeof(IDeadLetterIngestionHealthChecker)));
        }

        [Fact]
        public void WithTelemetryEnabled_RegistersRealOperationInstrumentation()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = true });
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            var instrumentation = services.BuildServiceProvider().GetRequiredService<IDeadLetterOperationInstrumentation>();
            Assert.IsType<DeadLetterOperationInstrumentation>(instrumentation);
        }

        [Fact]
        public void WithTelemetryDisabled_RegistersNullOperationInstrumentation()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            var instrumentation = services.BuildServiceProvider().GetRequiredService<IDeadLetterOperationInstrumentation>();
            Assert.IsType<NullDeadLetterOperationInstrumentation>(instrumentation);
        }

        [Fact]
        public void WithTelemetryEnabled_RegistersRealCleanupInstrumentation()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = true });
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            var instrumentation = services.BuildServiceProvider().GetRequiredService<IDeadLetterCleanupInstrumentation>();
            Assert.IsType<DeadLetterCleanupInstrumentation>(instrumentation);
        }

        [Fact]
        public void WithTelemetryDisabled_RegistersNullCleanupInstrumentation()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            var instrumentation = services.BuildServiceProvider().GetRequiredService<IDeadLetterCleanupInstrumentation>();
            Assert.IsType<NullDeadLetterCleanupInstrumentation>(instrumentation);
        }

        [Fact]
        public void CallingTwice_DoesNotRegisterDuplicateServices()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });
            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.Equal(1, services.Count(s => s.ImplementationType == typeof(DeadLetterCleanupBackgroundService)));
        }
    }

    public class WithDeadLetterTrackingForMessageHandler
    {
        private static IMessageHandlerBuilder<OrderPlaced> BuildMessageHandlerBuilder(string queueName, string providerName, ServiceCollection? services = null)
        {
            services ??= new ServiceCollection();
            services.AddSingleton<IHandlerSettings<OrderPlaced>>(new StubHandlerSettings(queueName, providerName));
            return new StubMessageHandlerBuilder<OrderPlaced>(services);
        }

        private static IMessageHandlerBuilder<OrderPlaced> BuildMessageHandlerBuilderWithDeadLetterTracking(string queueName, string providerName, ServiceCollection? services = null)
        {
            services ??= new ServiceCollection();
            var flowlyBuilder = new StubFlowlyBuilder(services);
            flowlyBuilder.AddDeadLetterTracking(_ => { });
            return BuildMessageHandlerBuilder(queueName, providerName, services);
        }

        [Fact]
        public void ThrowsInvalidOperation_WhenDeadLetterTrackingNotConfigured()
        {
            var builder = BuildMessageHandlerBuilder("orders", "primary");

            Assert.Throws<InvalidOperationException>(() => builder.WithDeadLetterTracking());
        }

        [Fact]
        public void RegistersIngestionSettings()
        {
            var builder = BuildMessageHandlerBuilderWithDeadLetterTracking("orders", "primary");

            builder.WithDeadLetterTracking();

            var settings = builder.Services
                .Where(s => s.ServiceType == typeof(DeadLetterIngestionSettings))
                .Select(s => s.ImplementationInstance)
                .OfType<DeadLetterIngestionSettings>()
                .FirstOrDefault();

            Assert.NotNull(settings);
            Assert.Equal("orders", settings.QueueName);
            Assert.Equal("primary", settings.ProviderName);
        }

        [Fact]
        public void RegistersIngestionBackgroundService()
        {
            var builder = BuildMessageHandlerBuilderWithDeadLetterTracking("orders", "primary");

            builder.WithDeadLetterTracking();

            var ingestionService = Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(builder.Services));

            Assert.Equal("orders", ingestionService.Settings.QueueName);
        }

        [Fact]
        public void TwoDistinctQueues_RegistersOneIngestionServicePerQueue()
        {
            var services = new ServiceCollection();
            BuildMessageHandlerBuilderWithDeadLetterTracking("orders", "primary", services).WithDeadLetterTracking();
            BuildMessageHandlerBuilder("payments", "primary", services).WithDeadLetterTracking();

            var queueNames = ResolveHostedServices<DeadLetterIngestionBackgroundService>(services).Select(s => s.Settings.QueueName).Order();

            Assert.Equal(["orders", "payments"], queueNames);
        }

        [Fact]
        public void CallingTwiceForSameQueue_DoesNotRegisterDuplicate()
        {
            var builder = BuildMessageHandlerBuilderWithDeadLetterTracking("orders", "primary");

            builder.WithDeadLetterTracking();
            builder.WithDeadLetterTracking();

            var count = builder.Services.Count(s => s.ServiceType == typeof(DeadLetterIngestionSettings));

            Assert.Equal(1, count);
            Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(builder.Services));
        }

        [Fact]
        public void SameQueueOnTwoProviders_RegistersAnIngestionServiceForEach()
        {
            var services = new ServiceCollection();
            BuildMessageHandlerBuilderWithDeadLetterTracking("orders", "primary", services).WithDeadLetterTracking();
            BuildMessageHandlerBuilder("orders", "secondary", services).WithDeadLetterTracking();

            var providers = ResolveHostedServices<DeadLetterIngestionBackgroundService>(services).Select(s => s.Settings.ProviderName).Order();

            Assert.Equal(["primary", "secondary"], providers);
        }

        [Fact]
        public void SameQueueOnTheSameProviderDifferingInCase_RegistersOneIngestionService()
        {
            var services = new ServiceCollection();
            BuildMessageHandlerBuilderWithDeadLetterTracking("orders", "primary", services).WithDeadLetterTracking();
            BuildMessageHandlerBuilder("Orders", "PRIMARY", services).WithDeadLetterTracking();

            Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(services));
        }

        [Fact]
        public void AfterDeadLetterSourceForSameQueue_RegistersSingleIngestionService()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IMessageBusClientRegistry>(new FakeMessageBusClientRegistry(new FakeMessageBusClient()));
            new StubFlowlyBuilder(services).AddDeadLetterTracking(_ => { }).AddDeadLetterSource<OrderPlaced>();

            BuildMessageHandlerBuilder("order-placed", "azure-service-bus", services).WithDeadLetterTracking();

            Assert.Single(ResolveHostedServices<DeadLetterIngestionBackgroundService>(services));
        }
    }

    public class AddDeadLetterReadAccess
    {
        [Fact]
        public void RegistersDeadLetterService()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterReadAccess(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ServiceType == typeof(IDeadLetterService)));
        }

        [Fact]
        public void RegistersDeadLetterRepository()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterReadAccess(_ => { });

            Assert.NotNull(services.FirstOrDefault(s => s.ImplementationType == typeof(DeadLetterRepository)));
        }

        [Fact]
        public void DoesNotRegisterIngestionOrCleanupBackgroundServices()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterReadAccess(_ => { });

            Assert.DoesNotContain(services, s => s.ImplementationType == typeof(DeadLetterCleanupBackgroundService));
            Assert.DoesNotContain(services, s => s.ImplementationType == typeof(DeadLetterMetricsBackgroundService));
        }

        [Fact]
        public void ResolvesDeadLetterRepositoryFromServiceProvider()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(new FlowlyOptions());
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterReadAccess(_ => { });

            using var serviceProvider = services.BuildServiceProvider();
            using var scope = serviceProvider.CreateScope();

            Assert.IsType<DeadLetterRepository>(scope.ServiceProvider.GetRequiredService<IDeadLetterRepository>());
        }

        [Fact]
        public void WithTelemetryEnabled_RegistersRealOperationInstrumentation()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = true });
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterReadAccess(_ => { });

            var instrumentation = services.BuildServiceProvider().GetRequiredService<IDeadLetterOperationInstrumentation>();
            Assert.IsType<DeadLetterOperationInstrumentation>(instrumentation);
        }
    }

    private static IEventHandlerBuilder<OrderPlaced> BuildEventHandlerBuilder(
        string topicName,
        string subscriptionName,
        string providerName,
        ServiceCollection? services = null)
    {
        services ??= new ServiceCollection();
        return new StubEventHandlerBuilder<OrderPlaced>(services, topicName, subscriptionName, providerName);
    }

    private static IEventHandlerBuilder<OrderPlaced> BuildEventHandlerBuilderWithDeadLetterTracking(
        string topicName,
        string subscriptionName,
        string providerName,
        ServiceCollection? services = null)
    {
        services ??= new ServiceCollection();
        var flowlyBuilder = new StubFlowlyBuilder(services);
        flowlyBuilder.AddDeadLetterTracking(_ => { });
        return new StubEventHandlerBuilder<OrderPlaced>(services, topicName, subscriptionName, providerName);
    }

    public class WithDeadLetterTrackingForEventHandler
    {
        [Fact]
        public void ThrowsInvalidOperation_WhenDeadLetterTrackingNotConfigured()
        {
            var builder = BuildEventHandlerBuilder("order-placed", "notification-handler", "primary");

            Assert.Throws<InvalidOperationException>(() => builder.WithDeadLetterTracking());
        }

        [Fact]
        public void RegistersIngestionSettings()
        {
            var builder = BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary");

            builder.WithDeadLetterTracking();

            var settings = builder.Services
                .Where(s => s.ServiceType == typeof(EventSubscriptionDeadLetterIngestionSettings))
                .Select(s => s.ImplementationInstance)
                .OfType<EventSubscriptionDeadLetterIngestionSettings>()
                .FirstOrDefault();

            Assert.NotNull(settings);
            Assert.Equal("order-placed", settings.TopicName);
            Assert.Equal("notification-handler", settings.SubscriptionName);
            Assert.Equal("primary", settings.ProviderName);
        }

        [Fact]
        public void RegistersIngestionBackgroundService()
        {
            var builder = BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary");

            builder.WithDeadLetterTracking();

            var ingestionService = Assert.Single(ResolveHostedServices<EventSubscriptionDeadLetterIngestionBackgroundService>(builder.Services));

            Assert.Equal("notification-handler", ingestionService.Settings.SubscriptionName);
        }

        [Fact]
        public void TwoDistinctSubscriptions_RegistersOneIngestionServicePerSubscription()
        {
            var services = new ServiceCollection();
            BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary", services).WithDeadLetterTracking();
            BuildEventHandlerBuilder("order-placed", "audit-log-handler", "primary", services).WithDeadLetterTracking();

            var subscriptionNames = ResolveHostedServices<EventSubscriptionDeadLetterIngestionBackgroundService>(services).Select(s => s.Settings.SubscriptionName).Order();

            Assert.Equal(["audit-log-handler", "notification-handler"], subscriptionNames);
        }

        [Fact]
        public void CallingTwiceForSameSubscription_DoesNotRegisterDuplicate()
        {
            var builder = BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary");

            builder.WithDeadLetterTracking();
            builder.WithDeadLetterTracking();

            var settingsCount = builder.Services
                .Count(s => s.ServiceType == typeof(EventSubscriptionDeadLetterIngestionSettings));

            Assert.Equal(1, settingsCount);
            Assert.Single(ResolveHostedServices<EventSubscriptionDeadLetterIngestionBackgroundService>(builder.Services));
        }

        [Fact]
        public void SameSubscriptionOnTwoProviders_RegistersAnIngestionServiceForEach()
        {
            var services = new ServiceCollection();
            BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary", services).WithDeadLetterTracking();
            BuildEventHandlerBuilder("order-placed", "notification-handler", "secondary", services).WithDeadLetterTracking();

            var providers = ResolveHostedServices<EventSubscriptionDeadLetterIngestionBackgroundService>(services).Select(s => s.Settings.ProviderName).Order();

            Assert.Equal(["primary", "secondary"], providers);
        }

        [Fact]
        public void SameSubscriptionOnTheSameProviderDifferingInCase_RegistersOneIngestionService()
        {
            var services = new ServiceCollection();
            BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary", services).WithDeadLetterTracking();
            BuildEventHandlerBuilder("Order-Placed", "Notification-Handler", "PRIMARY", services).WithDeadLetterTracking();

            Assert.Single(ResolveHostedServices<EventSubscriptionDeadLetterIngestionBackgroundService>(services));
        }

        [Fact]
        public void TwoDistinctSubscriptions_BothRegistered()
        {
            var services = new ServiceCollection();
            var builderA = BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "notification-handler", "primary", services);
            var builderB = BuildEventHandlerBuilderWithDeadLetterTracking("order-placed", "audit-log-handler", "primary", services);

            builderA.WithDeadLetterTracking();
            builderB.WithDeadLetterTracking();

            var settingsCount = services
                .Count(s => s.ServiceType == typeof(EventSubscriptionDeadLetterIngestionSettings));

            Assert.Equal(2, settingsCount);
        }
    }

    public class RequeueCompletionRegistration
    {
        [Fact]
        public void AddDeadLetterTracking_RegistersRequeueCompletionQueueAndProcessorForQueueCapableProvidersOnly()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("streams", new FakeStreamOnlyClient(), null);
            registry.Register("primary", new FakeMessageBusClient(), null);
            registry.Register("secondary", new FakeMessageBusClient(), null);
            var primaryManifest = new ProviderQueueManifest("primary", true, "RabbitMQ");
            var secondaryManifest = new ProviderQueueManifest("secondary", false, "AzureServiceBus");
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            services.AddSingleton(primaryManifest);
            services.AddSingleton(secondaryManifest);
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });
            services.AddSingleton<IHandlerInstrumentation>(new NullHandlerInstrumentation());
            services.AddSingleton<NonRetryableExceptionClassifier>();
            services.AddLogging();
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });

            Assert.Contains(primaryManifest.Queues, q => q.QueueName == "flowlysys-dead-letter-requeue-succeeded" && q.IsSystemQueue);
            Assert.Contains(secondaryManifest.Queues, q => q.QueueName == "flowlysys-dead-letter-requeue-succeeded" && q.IsSystemQueue);
            using var provider = services.BuildServiceProvider();
            var processors = provider.GetServices<IHostedService>()
                .OfType<MessageProcessingBackgroundService<FlowlysysDeadLetterRequeueSucceededMessage>>()
                .ToList();
            Assert.Equal(2, processors.Count);
        }

        [Fact]
        public void AddDeadLetterSource_DeduplicatesCompletionProcessorPerProvider()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", new FakeMessageBusClient(), null);
            var manifest = new ProviderQueueManifest("primary", true, "RabbitMQ");
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            services.AddSingleton(manifest);
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });
            services.AddSingleton<IHandlerInstrumentation>(new NullHandlerInstrumentation());
            services.AddSingleton<NonRetryableExceptionClassifier>();
            services.AddLogging();
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterTracking(_ => { });
            flowlyBuilder.AddDeadLetterSource<OrderPlaced>();

            Assert.Single(manifest.Queues, q => q.QueueName == "flowlysys-dead-letter-requeue-succeeded");
            using var provider = services.BuildServiceProvider();
            var processors = provider.GetServices<IHostedService>()
                .OfType<MessageProcessingBackgroundService<FlowlysysDeadLetterRequeueSucceededMessage>>()
                .ToList();
            Assert.Single(processors);
        }

        [Fact]
        public void AddDeadLetterReadAccess_DoesNotRegisterCompletionQueueOrProcessor()
        {
            var services = new ServiceCollection();
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", new FakeMessageBusClient(), null);
            var manifest = new ProviderQueueManifest("primary", true, "RabbitMQ");
            services.AddSingleton<IMessageBusClientRegistry>(registry);
            services.AddSingleton(manifest);
            services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });
            var flowlyBuilder = new StubFlowlyBuilder(services);

            flowlyBuilder.AddDeadLetterReadAccess(_ => { });

            Assert.Empty(manifest.Queues);
            Assert.DoesNotContain(services, s => s.ServiceType == typeof(MessageHandler<FlowlysysDeadLetterRequeueSucceededMessage>));
        }
    }

    private static List<THostedService> ResolveHostedServices<THostedService>(IServiceCollection services)
    {
        services.AddLogging();
        services.AddSingleton(new FlowlyOptions { EnableTelemetry = false });
        services.AddSingleton<IHandlerInstrumentation>(new NullHandlerInstrumentation());
        services.AddSingleton<NonRetryableExceptionClassifier>();
        services.AddSingleton<IMessageBusClientRegistry>(new FakeMessageBusClientRegistry(new FakeMessageBusClient()));

        using var serviceProvider = services.BuildServiceProvider();

        return serviceProvider.GetServices<IHostedService>().OfType<THostedService>().ToList();
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private sealed class StubEventHandlerBuilder<TEvent>(
        IServiceCollection services,
        string topicName,
        string subscriptionName,
        string providerName) : IEventHandlerBuilder<TEvent>
        where TEvent : class
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
        public string TopicName => topicName;
        public string SubscriptionName => subscriptionName;
        public string ProviderName => providerName;
    }

    private sealed class StubMessageHandlerBuilder<TMessage>(IServiceCollection services) : IMessageHandlerBuilder<TMessage>
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }

    private sealed class StubHandlerSettings(string queueName, string providerName) : IHandlerSettings<OrderPlaced>
    {
        public string QueueName => queueName;
        public string ProviderName => providerName;
        public string HandlerName => "test-handler";
        public bool ReadAndDelete => false;
        public int MaxConcurrentCalls => 1;
        public int MaxRetries => 0;
        public int RetryDelaySeconds => 0;
        public int MaxMessagesBeforeProcessing => 1;
        public TimeSpan MaxWaitTime => TimeSpan.FromSeconds(30);
    }

    private record OrderPlaced;
}