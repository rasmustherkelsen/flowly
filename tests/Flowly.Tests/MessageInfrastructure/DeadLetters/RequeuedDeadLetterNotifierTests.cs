using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.DeadLetters;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flowly.Tests.MessageInfrastructure.DeadLetters;

public class RequeuedDeadLetterNotifierTests
{
    public class NotifySucceeded
    {
        [Fact]
        public async Task PublishesSystemMessageToResolvedQueueOnSpecifiedProvider()
        {
            var sender = new RecordingSender();
            var client = new RecordingClient(sender);
            var registry = new MessageBusClientRegistry();
            registry.Register("secondary", client, null);
            var notifier = new RequeuedDeadLetterNotifier(
                registry,
                new KebabCaseTopologyNameResolver(),
                NullLogger<RequeuedDeadLetterNotifier>.Instance);

            await notifier.NotifySucceeded("secondary", "dl-42");

            Assert.Equal("flowlysys-dead-letter-requeue-succeeded", client.RequestedQueueName);
            var sent = Assert.Single(sender.SentMessages);
            var systemMessage = Assert.IsType<FlowlysysDeadLetterRequeueSucceededMessage>(sent.Message);
            Assert.Equal("dl-42", systemMessage.DeadLetterMessageId);
        }

        [Fact]
        public async Task UsesConfiguredTopologyNameResolver()
        {
            var sender = new RecordingSender();
            var client = new RecordingClient(sender);
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", client, null);
            var notifier = new RequeuedDeadLetterNotifier(
                registry,
                new DotCaseTopologyNameResolver(),
                NullLogger<RequeuedDeadLetterNotifier>.Instance);

            await notifier.NotifySucceeded("primary", "dl-1");

            Assert.Equal("flowlysys.dead.letter.requeue.succeeded", client.RequestedQueueName);
        }

        [Fact]
        public async Task WhenBrokerSendFails_LogsWarningAndDoesNotThrow()
        {
            var sender = new RecordingSender { ExceptionToThrow = new InvalidOperationException("Queue missing") };
            var client = new RecordingClient(sender);
            var registry = new MessageBusClientRegistry();
            registry.Register("primary", client, null);
            var logger = new CapturingLogger();
            var notifier = new RequeuedDeadLetterNotifier(
                registry,
                new KebabCaseTopologyNameResolver(),
                logger);

            await notifier.NotifySucceeded("primary", "dl-99");

            var warning = Assert.Single(logger.Warnings);
            Assert.Contains("dl-99", warning);
            Assert.Contains("primary", warning);
        }
    }

    private sealed class RecordingSender : IMessageBusSender
    {
        public List<(object Message, MessageProperties Properties)> SentMessages { get; } = [];
        public Exception? ExceptionToThrow { get; set; }

        public Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            if (ExceptionToThrow is not null)
                throw ExceptionToThrow;

            SentMessages.Add((message!, messageProperties));
            return Task.CompletedTask;
        }

        public Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingClient(IMessageBusSender sender) : IMessageBusClient
    {
        public string MessagingSystem => "fake";
        public string? RequestedQueueName { get; private set; }

        public Task<IMessageBusSender> CreateMessageBusSender(string queueName)
        {
            RequestedQueueName = queueName;
            return Task.FromResult(sender);
        }

        public Task<IMessageBusProcessor<TMessage>> CreateProcessor<TMessage>(string queueName, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IMessageBusReceiver> CreateReceiver(string queueName) => throw new NotImplementedException();

        public Task<IExecutionLaneProcessor> CreateExecutionLaneProcessor(string queueName, string laneFilter, MessageBusProcessorOptions options) => throw new NotImplementedException();

        public Task<IDeadLetterReceiver> CreateDeadLetterReceiver(string queueName) => throw new NotImplementedException();

        public Task<long> GetDeadLetterMessageCount(string queueName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class CapturingLogger : ILogger<RequeuedDeadLetterNotifier>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }
}
