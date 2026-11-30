using Flowly.Jobs.BackgroundServices;
using Flowly.Jobs.Tests.Fakes;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.Tests.BackgroundServices;

public class JobStartTimeoutWarningServiceTests
{
    public class StartAsync
    {
        [Fact]
        public async Task WithQueueTimeToLiveShorterThanStartTimeout_LogsWarning()
        {
            var logger = new FakeLogger<JobStartTimeoutWarningService<LongStartTimeoutJobMessage>>();
            var service = new JobStartTimeoutWarningService<LongStartTimeoutJobMessage>(
                Settings<LongStartTimeoutJobMessage>(),
                [Manifest("AzureServiceBus", new DeferredQueueRegistration("job-queue"))],
                logger);

            await service.StartAsync(CancellationToken.None);

            var message = Assert.Single(logger.Messages);
            Assert.Equal(LogLevel.Warning, message.Level);
            Assert.Contains("job-queue", message.Message);
        }

        [Fact]
        public async Task WithDefaultQueueTimeToLiveAndDefaultStartTimeout_LogsNothing()
        {
            var logger = new FakeLogger<JobStartTimeoutWarningService<DefaultStartTimeoutJobMessage>>();
            var service = new JobStartTimeoutWarningService<DefaultStartTimeoutJobMessage>(
                Settings<DefaultStartTimeoutJobMessage>(),
                [Manifest("AzureServiceBus", new DeferredQueueRegistration("job-queue"))],
                logger);

            await service.StartAsync(CancellationToken.None);

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task WithQueueTimeToLiveAsLongAsStartTimeout_LogsNothing()
        {
            var logger = new FakeLogger<JobStartTimeoutWarningService<LongStartTimeoutJobMessage>>();
            var queue = new DeferredQueueRegistration("job-queue", DefaultMessageTimeToLive: TimeSpan.FromDays(7));
            var service = new JobStartTimeoutWarningService<LongStartTimeoutJobMessage>(Settings<LongStartTimeoutJobMessage>(), [Manifest("AzureServiceBus", queue)], logger);

            await service.StartAsync(CancellationToken.None);

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task OnInMemoryTransport_LogsNothing()
        {
            var logger = new FakeLogger<JobStartTimeoutWarningService<LongStartTimeoutJobMessage>>();
            var service = new JobStartTimeoutWarningService<LongStartTimeoutJobMessage>(
                Settings<LongStartTimeoutJobMessage>(),
                [Manifest("InMemory", new DeferredQueueRegistration("job-queue"))],
                logger);

            await service.StartAsync(CancellationToken.None);

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task OnRabbitMqWithoutDeadLetterOnMessageExpiration_LogsNothing()
        {
            var logger = new FakeLogger<JobStartTimeoutWarningService<LongStartTimeoutJobMessage>>();
            var queue = new DeferredQueueRegistration("job-queue", DeadLetterOnMessageExpiration: false);
            var service = new JobStartTimeoutWarningService<LongStartTimeoutJobMessage>(Settings<LongStartTimeoutJobMessage>(), [Manifest("RabbitMQ", queue)], logger);

            await service.StartAsync(CancellationToken.None);

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task OnRabbitMqWithDefaultDeadLetterOnMessageExpiration_LogsWarning()
        {
            var logger = new FakeLogger<JobStartTimeoutWarningService<LongStartTimeoutJobMessage>>();
            var service = new JobStartTimeoutWarningService<LongStartTimeoutJobMessage>(
                Settings<LongStartTimeoutJobMessage>(),
                [Manifest("RabbitMQ", new DeferredQueueRegistration("job-queue"))],
                logger);

            await service.StartAsync(CancellationToken.None);

            Assert.Single(logger.Messages);
        }
    }

    private static HandlerSettings<TMessage> Settings<TMessage>()
        => new("job-queue", "primary", "JobHandler", false, 1, 0, 0, 0, TimeSpan.Zero);

    private static ProviderQueueManifest Manifest(string transportType, DeferredQueueRegistration queue)
    {
        var manifest = new ProviderQueueManifest("primary", true, transportType);
        manifest.Add(queue);
        return manifest;
    }

    [JobStartTimeout("7.00:00:00")]
    private record LongStartTimeoutJobMessage(string Description, string JobTypeName) : IJobMessage;

    private record DefaultStartTimeoutJobMessage(string Description, string JobTypeName) : IJobMessage;
}
