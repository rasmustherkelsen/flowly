using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.RabbitMQ;

internal sealed class RabbitMqClientLoggerBinding(RabbitMqMessageBusClient messageBusClient, ILoggerFactory loggerFactory) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        messageBusClient.Logger = loggerFactory.CreateLogger("Flowly.RabbitMQ");

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
