using Flowly.Transport;
using Microsoft.Extensions.Logging;

namespace Flowly.Tests.Fakes;

internal sealed class FakeQueueAndPartitionedStreamClient : FakeMessageBusClient, IPartitionedStreamCapableMessageBusClient
{
    public Task<IMessageBusProcessor<TMessage>> CreateStreamProcessor<TMessage>(string queueName, StartPosition startPosition, MessageBusProcessorOptions options)
        => throw new NotSupportedException();

    public Task<IPartitionedStreamConsumer<TMessage>> CreatePartitionedStreamConsumer<TMessage>(
        string queueName,
        int partitionCount,
        Func<int, CancellationToken, Task<StartPosition>> resolveStartPosition,
        MessageBusProcessorOptions options,
        ILogger logger)
        => throw new NotSupportedException();
}
