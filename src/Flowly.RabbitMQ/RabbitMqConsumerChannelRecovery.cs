using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ;

internal sealed record RabbitMqChannelRecoverySettings(Func<CancellationToken, Task<IChannel?>> ReopenChannel, Func<ILogger> Logger, TimeSpan RetryDelay)
{
    internal static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);
}

internal sealed class RabbitMqConsumerChannelRecovery(IChannel channel, string queueName, RabbitMqChannelRecoverySettings? settings) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopped = new();
    private Func<IChannel, CancellationToken, Task<string>>? _startConsuming;
    private int _recovering;

    internal Task RecoveryCompleted { get; private set; } = Task.CompletedTask;

    public IChannel Channel { get; private set; } = channel;

    public string? ConsumerTag { get; private set; }

    public async Task Start(Func<IChannel, CancellationToken, Task<string>> startConsuming, CancellationToken cancellationToken)
    {
        _startConsuming = startConsuming;
        ConsumerTag = await startConsuming(Channel, cancellationToken);
        Channel.ChannelShutdownAsync += OnChannelShutdown;
    }

    public async Task Stop(CancellationToken cancellationToken)
    {
        await _stopped.CancelAsync();

        if (ConsumerTag == null) return;

        try
        {
            await Channel.BasicCancelAsync(ConsumerTag, cancellationToken: cancellationToken);
        }
        catch (AlreadyClosedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopped.CancelAsync();
        Channel.ChannelShutdownAsync -= OnChannelShutdown;

        if (ConsumerTag != null)
        {
            try
            {
                await Channel.BasicCancelAsync(ConsumerTag);
            }
            catch
            {
                /* ignore errors during disposal */
            }
        }

        await Discard(Channel);
    }

    private Task OnChannelShutdown(object sender, ShutdownEventArgs shutdownEventArgs)
    {
        if (settings is null || _stopped.IsCancellationRequested || shutdownEventArgs.Initiator == ShutdownInitiator.Application || shutdownEventArgs.ReplyCode == 200)
        {
            return Task.CompletedTask;
        }

        settings.Logger().LogError(
            "The channel consuming queue {QueueName} was closed ({ReplyCode} {ReplyText}); a handler running longer than the broker's consumer acknowledgement timeout is one cause, and the broker redelivers its message",
            queueName,
            shutdownEventArgs.ReplyCode,
            shutdownEventArgs.ReplyText);

        if (Interlocked.CompareExchange(ref _recovering, 1, 0) == 0)
        {
            RecoveryCompleted = Task.Run(() => Recover(settings));
        }

        return Task.CompletedTask;
    }

    private async Task Recover(RabbitMqChannelRecoverySettings recoverySettings)
    {
        try
        {
            var resumed = false;

            while (!resumed && !_stopped.IsCancellationRequested)
            {
                try
                {
                    await Resume(recoverySettings);
                    resumed = true;
                }
                catch (OperationCanceledException) when (_stopped.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    recoverySettings.Logger().LogWarning(exception, "Resuming consumption of queue {QueueName} on a new channel failed and is retried after {RetryDelay}", queueName, recoverySettings.RetryDelay);
                    await Task.Delay(recoverySettings.RetryDelay, _stopped.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _recovering, 0);
        }
    }

    private async Task Resume(RabbitMqChannelRecoverySettings recoverySettings)
    {
        var next = await recoverySettings.ReopenChannel(_stopped.Token);

        if (next is null)
        {
            recoverySettings.Logger().LogInformation("The connection consuming queue {QueueName} is closed; the client's automatic recovery restores the consumer", queueName);
            return;
        }

        var previous = Channel;
        previous.ChannelShutdownAsync -= OnChannelShutdown;
        Channel = next;
        ConsumerTag = null;

        await Discard(previous);

        ConsumerTag = await _startConsuming!(next, _stopped.Token);
        next.ChannelShutdownAsync += OnChannelShutdown;
        recoverySettings.Logger().LogInformation("Consumption of queue {QueueName} resumed on a new channel", queueName);
    }

    private static async Task Discard(IChannel channelToDiscard)
    {
        try
        {
            await channelToDiscard.CloseAsync();
        }
        catch
        {
            /* the channel is already closed */
        }

        try
        {
            await channelToDiscard.DisposeAsync();
        }
        catch
        {
            /* ignore errors during disposal */
        }
    }
}
