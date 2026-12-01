using System.Threading.Channels;
using Flowly.Transport;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ;

internal class RabbitMqMessageBusReceiver(IChannel channel, string queueName, RabbitMqChannelRecoverySettings? recoverySettings = null) : IMessageBusReceiver
{
    private readonly Channel<BufferedDelivery> _messageBuffer = Channel.CreateUnbounded<BufferedDelivery>();
    private readonly RabbitMqConsumerChannelRecovery _recovery = new(channel, queueName, recoverySettings);
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private bool _consuming;

    public async Task<IReadOnlyCollection<IReceivedMessage<TMessage>>> ReceiveMessages<TMessage>(
        int maxMessagesBeforeProcessing,
        TimeSpan maxWaitTime,
        CancellationToken cancellationToken = default)
    {
        await EnsureConsuming(maxMessagesBeforeProcessing, cancellationToken);

        var messages = new List<IReceivedMessage<TMessage>>(maxMessagesBeforeProcessing);
        var dropped = 0;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(maxWaitTime);

        while (messages.Count < maxMessagesBeforeProcessing)
        {
            try
            {
                dropped += AddUnlessStale(messages, await _messageBuffer.Reader.ReadAsync(timeoutCts.Token));
            }
            catch (OperationCanceledException)
            {
                while (messages.Count < maxMessagesBeforeProcessing && _messageBuffer.Reader.TryRead(out var buffered))
                {
                    dropped += AddUnlessStale(messages, buffered);
                }

                break;
            }
        }

        LogDropped(dropped);

        return messages;
    }

    public async Task CompleteMessages<TMessage>(IReadOnlyCollection<IReceivedMessage<TMessage>> messages, CancellationToken cancellationToken = default)
    {
        var notAcknowledged = 0;

        foreach (var message in messages)
        {
            if (message is RabbitMqBatchReceivedMessage<TMessage> batchMessage)
            {
                if (!await batchMessage.TryComplete(cancellationToken))
                    notAcknowledged++;
            }
            else
            {
                await message.Complete(cancellationToken);
            }
        }

        if (notAcknowledged > 0)
        {
            recoverySettings?.Logger().LogWarning(
                "{Count} messages of queue {QueueName} were not acknowledged because the channel they were received on was closed; the broker delivers them again",
                notAcknowledged,
                queueName);
        }
    }

    public ValueTask DisposeAsync() => _recovery.DisposeAsync();

    private static int AddUnlessStale<TMessage>(List<IReceivedMessage<TMessage>> messages, BufferedDelivery delivery)
    {
        if (IsStale(delivery)) return 1;

        messages.Add(new RabbitMqBatchReceivedMessage<TMessage>(delivery.Channel, delivery.DeliveryTag, delivery.Body, delivery.Properties));

        return 0;
    }

    private static bool IsStale(BufferedDelivery delivery) => delivery.Channel.IsClosed || delivery.ChannelShutdown.IsCancellationRequested;

    private void LogDropped(int dropped)
    {
        if (dropped == 0) return;

        recoverySettings?.Logger().LogWarning(
            "Dropped {Count} buffered messages of queue {QueueName} because the channel they were received on was closed or lost its connection; the broker delivers them again",
            dropped,
            queueName);
    }

    private async Task EnsureConsuming(int maxMessagesBeforeProcessing, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _consuming)) return;

        await _startLock.WaitAsync(cancellationToken);

        try
        {
            if (_consuming) return;

            // Prefetch is sized from the first call's batch size — every caller of this receiver
            // (e.g. BatchProcessingBackgroundService) polls repeatedly with the same constant value,
            // so a single long-lived consumer can be reused across calls instead of re-establishing
            // one (BasicConsumeAsync/BasicCancelAsync) on every poll. A consumer that the broker
            // closes or cancels is re-created with the same prefetch on a new channel.
            await _recovery.Start(
                (consumingChannel, consumer, ct) => StartConsuming(consumingChannel, consumer, (ushort)maxMessagesBeforeProcessing, ct),
                cancellationToken);

            Volatile.Write(ref _consuming, true);
        }
        finally
        {
            _startLock.Release();
        }
    }

    private async Task<string> StartConsuming(IChannel consumingChannel, AsyncEventingBasicConsumer consumer, ushort prefetchCount, CancellationToken cancellationToken)
    {
        await consumingChannel.BasicQosAsync(0, prefetchCount, false, cancellationToken);

        consumer.ReceivedAsync += (_, args) =>
        {
            _messageBuffer.Writer.TryWrite(new BufferedDelivery(
                consumingChannel,
                args.CancellationToken,
                args.DeliveryTag,
                args.Body.ToArray(),
                args.BasicProperties));

            return Task.CompletedTask;
        };

        return await consumingChannel.BasicConsumeAsync(queueName, false, consumer, cancellationToken);
    }

    private sealed record BufferedDelivery(IChannel Channel, CancellationToken ChannelShutdown, ulong DeliveryTag, ReadOnlyMemory<byte> Body, IReadOnlyBasicProperties Properties);
}
