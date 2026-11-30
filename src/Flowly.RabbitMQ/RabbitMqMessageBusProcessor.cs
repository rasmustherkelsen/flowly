using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ;

internal class RabbitMqMessageBusProcessor<TMessage>(
    IChannel channel,
    string queueName,
    MessageBusProcessorOptions options,
    RabbitMqStreamResumeOffset? streamResumeOffset = null,
    RabbitMqChannelRecoverySettings? recoverySettings = null) : IMessageBusProcessor<TMessage>
{
    private readonly RabbitMqConsumerChannelRecovery _recovery = new(channel, queueName, recoverySettings);
    private readonly List<Func<ErrorDetails, Task>> _processErrorHandlers = [];
    private readonly Lock _processErrorLock = new();
    private readonly List<Func<IReceivedMessage<TMessage>, CancellationToken, Task>> _processMessageHandlers = [];
    private readonly Lock _processMessageLock = new();

    public event Func<IReceivedMessage<TMessage>, CancellationToken, Task>? ProcessMessage
    {
        add
        {
            if (value != null)
                lock (_processMessageLock)
                {
                    _processMessageHandlers.Add(value);
                }
        }
        remove
        {
            if (value != null)
                lock (_processMessageLock)
                {
                    _processMessageHandlers.Remove(value);
                }
        }
    }

    public event Func<ErrorDetails, Task>? ProcessError
    {
        add
        {
            if (value != null)
                lock (_processErrorLock)
                {
                    _processErrorHandlers.Add(value);
                }
        }
        remove
        {
            if (value != null)
                lock (_processErrorLock)
                {
                    _processErrorHandlers.Remove(value);
                }
        }
    }

    public Task StartProcessingMessages(CancellationToken cancellationToken = default)
        => _recovery.Start(StartConsuming, cancellationToken);

    public Task StopProcessing(CancellationToken cancellationToken) => _recovery.Stop(cancellationToken);

    public ValueTask DisposeAsync() => _recovery.DisposeAsync();

    private async Task<string> StartConsuming(IChannel consumingChannel, AsyncEventingBasicConsumer consumer, CancellationToken cancellationToken)
    {
        var autoAck = options.ReceiveMode == MessageBusReceiveMode.ReceiveAndDelete;
        await consumingChannel.BasicQosAsync(
            0,
            (ushort)Math.Max(1, options.MaxConcurrentCalls),
            false,
            cancellationToken);

        consumer.ReceivedAsync += async (_, args) =>
        {
            var received = new RabbitMqReceivedMessage<TMessage>(consumingChannel, args, autoAck, IsStreamDelivery);

            if (streamResumeOffset is not null && received.Properties.StreamOffset is { } streamOffset)
            {
                await HandOverStreamDelivery(received, streamOffset, streamResumeOffset, args.CancellationToken);
                return;
            }

            await HandOver(received, args.CancellationToken);
        };

        consumer.ShutdownAsync += async (_, args) =>
        {
            if (args.ReplyCode == 200) return;
            List<Func<ErrorDetails, Task>> handlers;
            lock (_processErrorLock)
            {
                handlers = [.._processErrorHandlers];
            }

            var error = new ErrorDetails(new Exception($"Consumer shutdown: {args.ReplyText}"), queueName);
            foreach (var handler in handlers)
                await handler(error).ConfigureAwait(false);
        };

        return await consumingChannel.BasicConsumeAsync(
            queueName,
            autoAck,
            string.Empty,
            false,
            false,
            streamResumeOffset?.ConsumeArguments(),
            consumer,
            cancellationToken);
    }

    private bool IsStreamDelivery => streamResumeOffset is not null;

    private async Task HandOverStreamDelivery(IReceivedMessage<TMessage> received, long streamOffset, RabbitMqStreamResumeOffset resumeOffset, CancellationToken cancellationToken)
    {
        try
        {
            await HandOver(received, cancellationToken);
        }
        catch
        {
            resumeOffset.NotHandedOver(streamOffset);
            throw;
        }

        resumeOffset.HandedOver(streamOffset);
    }

    private async Task HandOver(IReceivedMessage<TMessage> received, CancellationToken cancellationToken)
    {
        List<Func<IReceivedMessage<TMessage>, CancellationToken, Task>> handlers;
        lock (_processMessageLock)
        {
            handlers = [.._processMessageHandlers];
        }

        foreach (var handler in handlers)
        {
            await handler(received, cancellationToken).ConfigureAwait(false);
        }
    }
}
