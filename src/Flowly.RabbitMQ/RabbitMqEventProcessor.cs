using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ;

internal class RabbitMqEventProcessor<TEvent>(
    IChannel channel,
    string queueName,
    MessageBusProcessorOptions options,
    RabbitMqChannelRecoverySettings? recoverySettings = null) : IMessageBusProcessor<TEvent>
{
    private readonly RabbitMqConsumerChannelRecovery _recovery = new(channel, queueName, recoverySettings);
    private readonly RabbitMqHandlerConcurrencyLimit _concurrencyLimit = new(options.MaxConcurrentCalls);
    private readonly AsyncEventHandlerList<Func<ErrorDetails, Task>> _processErrorHandlers = new();
    private readonly AsyncEventHandlerList<Func<IReceivedMessage<TEvent>, CancellationToken, Task>> _processMessageHandlers = new();

    public event Func<IReceivedMessage<TEvent>, CancellationToken, Task>? ProcessMessage
    {
        add => _processMessageHandlers.Add(value);
        remove => _processMessageHandlers.Remove(value);
    }

    public event Func<ErrorDetails, Task>? ProcessError
    {
        add => _processErrorHandlers.Add(value);
        remove => _processErrorHandlers.Remove(value);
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
        await consumingChannel.BasicQosAsync(
            0,
            (ushort)Math.Max(1, options.MaxConcurrentCalls),
            false,
            cancellationToken);

        consumer.ReceivedAsync += async (_, args) =>
        {
            var received = new RabbitMqReceivedMessage<TEvent>(consumingChannel, args);
            var handlers = _processMessageHandlers.Snapshot;

            if (!await _concurrencyLimit.TryEnter(args.CancellationToken)) return;

            try
            {
                foreach (var handler in handlers)
                {
                    await handler(received, args.CancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _concurrencyLimit.Exit();
            }
        };

        consumer.ShutdownAsync += async (_, args) =>
        {
            if (args.ReplyCode == 200) return;

            var error = new ErrorDetails(new Exception($"Consumer shutdown: {args.ReplyText}"), queueName);
            foreach (var handler in _processErrorHandlers.Snapshot)
            {
                await handler(error).ConfigureAwait(false);
            }
        };

        return await consumingChannel.BasicConsumeAsync(
            queueName,
            false,
            consumer,
            cancellationToken);
    }
}
