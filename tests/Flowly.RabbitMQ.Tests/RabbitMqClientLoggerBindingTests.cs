using Flowly.RabbitMQ.Tests.Fakes;
using Microsoft.Extensions.Logging;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqClientLoggerBindingTests
{
    public class StartAsync
    {
        [Fact]
        public async Task GivesTheClientTheFlowlyRabbitMqLogger()
        {
            var messageBusClient = new RabbitMqMessageBusClient(new FakeRabbitMqConnectionPool(new FakeConnection(new ChannelStub()), new FakeConnection(new ChannelStub())));
            var loggerFactory = new CategoryRecordingLoggerFactory();
            var rabbitMqClientLoggerBinding = new RabbitMqClientLoggerBinding(messageBusClient, loggerFactory);

            await rabbitMqClientLoggerBinding.StartAsync(CancellationToken.None);

            Assert.Equal(["Flowly.RabbitMQ"], loggerFactory.Categories);
            Assert.Same(loggerFactory.Logger, messageBusClient.Logger);
        }
    }

    private sealed class CategoryRecordingLoggerFactory : ILoggerFactory
    {
        public List<string> Categories { get; } = [];

        public RecordingLogger Logger { get; } = new();

        public ILogger CreateLogger(string categoryName)
        {
            Categories.Add(categoryName);

            return Logger;
        }

        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

        public void Dispose() { }
    }
}
