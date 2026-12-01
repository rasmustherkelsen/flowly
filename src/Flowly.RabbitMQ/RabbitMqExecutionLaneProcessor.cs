using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ;

internal class RabbitMqExecutionLaneProcessor(
    IChannel channel,
    string laneQueueName,
    MessageBusProcessorOptions options,
    RabbitMqChannelRecoverySettings? recoverySettings) : IExecutionLaneProcessor
{
    private readonly RabbitMqConsumerChannelRecovery _recovery = new(channel, laneQueueName, recoverySettings);
    private readonly RabbitMqHandlerConcurrencyLimit _concurrencyLimit = new(options.MaxConcurrentCalls);
    private readonly List<Func<ErrorDetails, Task>> _processErrorHandlers = [];
    private readonly Lock _processErrorLock = new();
    private readonly List<Func<IReceivedMessage, CancellationToken, Task>> _processMessageHandlers = [];
    private readonly Lock _processMessageLock = new();

    public RabbitMqExecutionLaneProcessor(
        IChannel channel,
        string queueName,
        string laneFilter,
        MessageBusProcessorOptions options,
        RabbitMqChannelRecoverySettings? recoverySettings = null)
        : this(channel, $"{queueName}.lane.{laneFilter}", options, recoverySettings)
    {
    }

    public event Func<IReceivedMessage, CancellationToken, Task>? ProcessMessage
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

    public Task StartProcessing(CancellationToken cancellationToken = default)
        => _recovery.Start(StartConsuming, cancellationToken);

    public Task StopProcessing(CancellationToken cancellationToken = default)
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
        await consumingChannel.QueueDeclareAsync(
            laneQueueName,
            true,
            false,
            false,
            cancellationToken: cancellationToken);

        var autoAck = options.ReceiveMode == MessageBusReceiveMode.ReceiveAndDelete;

        await consumingChannel.BasicQosAsync(0, (ushort)Math.Max(1, options.MaxConcurrentCalls), false, cancellationToken);

        consumer.ReceivedAsync += async (_, args) =>
        {
            if (!await _concurrencyLimit.TryEnter(autoAck ? CancellationToken.None : args.CancellationToken)) return;

            try
            {
                await Dispatch(consumingChannel, args, autoAck);
            }
            finally
            {
                _concurrencyLimit.Exit();
            }
        };

        consumer.ShutdownAsync += async (_, args) =>
        {
            if (args.ReplyCode == 200) return;
            List<Func<ErrorDetails, Task>> handlers;
            lock (_processErrorLock)
            {
                handlers = [.._processErrorHandlers];
            }

            var error = new ErrorDetails(new Exception($"Consumer shutdown: {args.ReplyText}"), laneQueueName);
            foreach (var handler in handlers)
                await handler(error).ConfigureAwait(false);
        };

        return await consumingChannel.BasicConsumeAsync(
            laneQueueName,
            autoAck,
            consumer,
            cancellationToken);
    }

    private async Task Dispatch(IChannel consumingChannel, BasicDeliverEventArgs args, bool autoAck)
    {
        var received = new RabbitMqUntypedReceivedMessage(args);
        List<Func<IReceivedMessage, CancellationToken, Task>> handlers;
        lock (_processMessageLock)
        {
            handlers = [.._processMessageHandlers];
        }

        try
        {
            foreach (var handler in handlers)
            {
                await handler(received, args.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            List<Func<ErrorDetails, Task>> errorHandlers;
            lock (_processErrorLock)
            {
                errorHandlers = [.._processErrorHandlers];
            }

            var error = new ErrorDetails(e, laneQueueName);
            foreach (var errorHandler in errorHandlers)
            {
                await errorHandler(error).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!autoAck)
                await consumingChannel.BasicAckAsync(args.DeliveryTag, false, args.CancellationToken);
        }
    }
}
