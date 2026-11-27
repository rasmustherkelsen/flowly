using Flowly.Transport;

namespace Flowly.Jobs.Tests.Fakes;

internal sealed class FakeQueueAndStreamClient : FakeMessageBusClient, IStreamCapableMessageBusClient
{
    public Task<IMessageBusProcessor<TMessage>> CreateStreamProcessor<TMessage>(string queueName, StartPosition startPosition, MessageBusProcessorOptions options)
        => throw new NotSupportedException();
}
