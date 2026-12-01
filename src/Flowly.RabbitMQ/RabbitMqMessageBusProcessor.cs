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
    private readonly RabbitMqHandlerConcurrencyLimit _concurrencyLimit = new(streamResumeOffset is null ? options.MaxConcurrentCalls : 1);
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

    public Task StopProcessing(CancellationToken cancellationToken)
    {
        _concurrencyLimit.Stop();

        return _recovery.Stop(cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _concurrencyLimit.Stop();

        return _recovery.DisposeAsync();
    }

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
            var waitForHandlerToken = autoAck ? CancellationToken.None : args.CancellationToken;

            if (streamResumeOffset is { } resumeOffset && received.Properties.StreamOffset is { } streamOffset)
            {
                await HandOverStreamDelivery(received, streamOffset, resumeOffset, waitForHandlerToken, args.CancellationToken);
                return;
            }

            await HandOverWhenAHandlerIsFree(received, waitForHandlerToken, args.CancellationToken);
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

    private async Task HandOverStreamDelivery(
        IReceivedMessage<TMessage> received,
        long streamOffset,
        RabbitMqStreamResumeOffset resumeOffset,
        CancellationToken waitForHandlerToken,
        CancellationToken cancellationToken)
    {
        bool handedOver;

        try
        {
            handedOver = await HandOverWhenAHandlerIsFree(received, waitForHandlerToken, cancellationToken);
        }
        catch
        {
            resumeOffset.NotHandedOver(streamOffset);
            throw;
        }

        if (handedOver)
            resumeOffset.HandedOver(streamOffset);
        else
            resumeOffset.NotHandedOver(streamOffset);
    }

    private async Task<bool> HandOverWhenAHandlerIsFree(IReceivedMessage<TMessage> received, CancellationToken waitForHandlerToken, CancellationToken cancellationToken)
    {
        if (!await _concurrencyLimit.TryEnter(waitForHandlerToken)) return false;

        try
        {
            await HandOver(received, cancellationToken);

            return true;
        }
        finally
        {
            _concurrencyLimit.Exit();
        }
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
