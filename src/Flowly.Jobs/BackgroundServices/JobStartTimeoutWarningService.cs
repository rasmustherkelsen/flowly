using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.BackgroundServices;

internal class JobStartTimeoutWarningService<TMessage>(
    IHandlerSettings<TMessage> handlerSettings,
    IEnumerable<ProviderQueueManifest> manifests,
    ILogger<JobStartTimeoutWarningService<TMessage>> logger) : IHostedService
    where TMessage : class, IJobMessage
{
    private const string InMemoryTransportType = "InMemory";
    private const string RabbitMqTransportType = "RabbitMQ";
    private static readonly TimeSpan DefaultQueueTimeToLive = TimeSpan.FromDays(1);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var startTimeout = JobStartTimeoutAttribute.Resolve(typeof(TMessage));

        if (FindQueueTimeToLive() is { } queueTimeToLive && queueTimeToLive < startTimeout)
            logger.LogWarning(
                "The queue '{QueueName}' of job {JobMessageType} expires messages after {QueueTimeToLive}, before the job start timeout of {StartTimeout}. " +
                "A job message that expires is never run, and the job stays Created until the job tracker fails it after its start deadline. " +
                "Set [JobStartTimeout] on the job contract and the queue time to live of the job handler to the same value",
                handlerSettings.QueueName, typeof(TMessage).Name, queueTimeToLive, startTimeout);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private TimeSpan? FindQueueTimeToLive()
    {
        var manifest = manifests.FirstOrDefault(m => ProviderNames.AreEqual(m.ProviderName, handlerSettings.ProviderName));
        var queue = manifest?.Queues.FirstOrDefault(q => string.Equals(q.QueueName, handlerSettings.QueueName, StringComparison.OrdinalIgnoreCase));

        if (manifest is null || queue is null || manifest.TransportType == InMemoryTransportType)
            return null;

        if (manifest.TransportType == RabbitMqTransportType && queue.DeadLetterOnMessageExpiration == false)
            return null;

        return queue.DefaultMessageTimeToLive ?? DefaultQueueTimeToLive;
    }
}
