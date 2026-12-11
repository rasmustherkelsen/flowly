using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ;

internal sealed record RabbitMqChannelRecoverySettings(
    Func<CancellationToken, Task<IChannel?>> ReopenChannel,
    Func<bool> IsConnectionOpen,
    Func<ILogger> Logger,
    TimeSpan RetryDelay)
{
    internal static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan DefaultMaxRetryDelay = TimeSpan.FromMinutes(5);

    internal static readonly TimeSpan RecentResumeWindow = TimeSpan.FromSeconds(60);

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public TimeSpan MaxRetryDelay { get; init; } = DefaultMaxRetryDelay;

    public bool ResumeAfterConnectionLoss { get; init; }
}

internal sealed class RabbitMqConsumerChannelRecovery(IChannel channel, string queueName, RabbitMqChannelRecoverySettings? settings) : IAsyncDisposable
{
    private const ushort ReplySuccess = 200;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _recoveryStartLock = new();
    private readonly CancellationTokenSource _stopped = new();
    private Func<IChannel, AsyncEventingBasicConsumer, CancellationToken, Task<string>>? _startConsuming;
    private RabbitMqBrokerCancellableConsumer? _consumer;
    private int _recovering;
    private long? _lastResumedAt;
    private TimeSpan _retryDelay;

    public IChannel? Channel { get; private set; } = channel;

    public string? ConsumerTag { get; private set; }

    internal Task RecoveryCompleted { get; private set; } = Task.CompletedTask;

    private bool IsRecovering => Volatile.Read(ref _recovering) == 1;

    public async Task Start(Func<IChannel, AsyncEventingBasicConsumer, CancellationToken, Task<string>> startConsuming, CancellationToken cancellationToken)
    {
        _startConsuming = startConsuming;
        await _gate.WaitAsync(cancellationToken);

        try
        {
            var current = Channel ?? throw new ObjectDisposedException(nameof(RabbitMqConsumerChannelRecovery));
            ConsumerTag = await Consume(current, cancellationToken);
            current.ChannelShutdownAsync += OnChannelShutdown;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task Stop(CancellationToken cancellationToken)
    {
        try
        {
            await StopRecovery(cancellationToken);
            await _gate.WaitAsync(cancellationToken);

            try
            {
                await CancelConsumer(cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            settings?.Logger().LogWarning(
                "Stopping the consumer of queue {QueueName} was cancelled before it had finished; the consumer is cancelled and its channel closed when the processor is disposed",
                queueName);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopRecovery(CancellationToken.None);
        await _gate.WaitAsync();

        try
        {
            if (Channel is not null)
            {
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

                    ConsumerTag = null;
                }

                await Discard(Channel);
                Channel = null;
            }

            _stopped.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopRecovery(CancellationToken cancellationToken)
    {
        if (!_stopped.IsCancellationRequested)
            await _stopped.CancelAsync();

        Task recoveryCompleted;

        lock (_recoveryStartLock)
        {
            recoveryCompleted = RecoveryCompleted;
        }

        await recoveryCompleted.WaitAsync(cancellationToken);
    }

    private async Task CancelConsumer(CancellationToken cancellationToken)
    {
        if (ConsumerTag == null) return;

        if (Channel is { IsOpen: true })
        {
            try
            {
                await Channel.BasicCancelAsync(ConsumerTag, cancellationToken: cancellationToken);
            }
            catch (OperationInterruptedException exception)
            {
                settings?.Logger().LogDebug(exception, "The consumer of queue {QueueName} was not cancelled because its channel closed", queueName);
            }
        }

        ConsumerTag = null;
    }

    private Task OnChannelShutdown(object sender, ShutdownEventArgs shutdownEventArgs)
    {
        if (settings is null || _stopped.IsCancellationRequested || IsClosedByApplication(shutdownEventArgs))
            return Task.CompletedTask;

        if (!settings.IsConnectionOpen() && !settings.ResumeAfterConnectionLoss)
        {
            settings.Logger().LogWarning(
                "The channel consuming queue {QueueName} was closed with its connection ({ReplyCode} {ReplyText}); " +
                "the RabbitMQ client's automatic connection recovery restores the consumer",
                queueName,
                shutdownEventArgs.ReplyCode,
                shutdownEventArgs.ReplyText);

            return Task.CompletedTask;
        }

        lock (_recoveryStartLock)
        {
            if (_stopped.IsCancellationRequested) return Task.CompletedTask;

            if (!settings.IsConnectionOpen())
            {
                settings.Logger().LogWarning(
                    "The channel consuming queue {QueueName} was closed with its connection ({ReplyCode} {ReplyText}); " +
                    "consuming resumes on a new channel once the connection is open again",
                    queueName,
                    shutdownEventArgs.ReplyCode,
                    shutdownEventArgs.ReplyText);
            }
            else if (IsRecovering)
            {
                settings.Logger().LogError(
                    "The broker closed the channel consuming queue {QueueName} ({ReplyCode} {ReplyText}) while consumption was being resumed; resuming goes on with a new channel",
                    queueName,
                    shutdownEventArgs.ReplyCode,
                    shutdownEventArgs.ReplyText);
            }
            else
            {
                settings.Logger().LogError(
                    "The broker closed the channel consuming queue {QueueName} ({ReplyCode} {ReplyText}); a handler running longer than the broker's consumer " +
                    "acknowledgement timeout is one possible cause, and the broker then redelivers that handler's message. Consuming resumes on a new channel",
                    queueName,
                    shutdownEventArgs.ReplyCode,
                    shutdownEventArgs.ReplyText);
            }

            StartRecovery(settings);
        }

        return Task.CompletedTask;
    }

    private Task OnConsumerCancelledByBroker(RabbitMqBrokerCancellableConsumer consumer, string consumerTag)
    {
        if (settings is null || _stopped.IsCancellationRequested || !IsCurrent(consumer))
            return Task.CompletedTask;

        lock (_recoveryStartLock)
        {
            if (_stopped.IsCancellationRequested) return Task.CompletedTask;

            if (IsRecovering)
            {
                settings.Logger().LogError(
                    "The broker cancelled consumer {ConsumerTag} of queue {QueueName} while consumption was being resumed; resuming goes on with a new channel",
                    consumerTag,
                    queueName);
            }
            else
            {
                settings.Logger().LogError(
                    "The broker cancelled consumer {ConsumerTag} of queue {QueueName}; a handler running longer than the broker's consumer acknowledgement timeout " +
                    "on a quorum queue is one possible cause. The channel is replaced and consuming resumes on a new channel",
                    consumerTag,
                    queueName);
            }

            StartRecovery(settings);
        }

        return Task.CompletedTask;
    }

    private bool IsCurrent(RabbitMqBrokerCancellableConsumer consumer) => ReferenceEquals(consumer, Volatile.Read(ref _consumer));

    private static bool IsClosedByApplication(ShutdownEventArgs shutdownEventArgs)
        => shutdownEventArgs.Initiator == ShutdownInitiator.Application || shutdownEventArgs.ReplyCode == ReplySuccess;

    private void StartRecovery(RabbitMqChannelRecoverySettings recoverySettings)
    {
        if (Interlocked.CompareExchange(ref _recovering, 1, 0) == 0)
            RecoveryCompleted = Task.Run(() => Recover(recoverySettings));
    }

    private async Task Recover(RabbitMqChannelRecoverySettings recoverySettings)
    {
        bool resumed;

        do
        {
            if (!WasResumedRecently(recoverySettings))
                _retryDelay = recoverySettings.RetryDelay;

            resumed = await WaitAfterARecentResume(recoverySettings) && await ResumeUntilConsuming(recoverySettings);
            Interlocked.Exchange(ref _recovering, 0);
        }
        while (resumed && WasConsumptionLostDuringRecovery(recoverySettings) && Interlocked.CompareExchange(ref _recovering, 1, 0) == 0);
    }

    private async Task<bool> WaitAfterARecentResume(RabbitMqChannelRecoverySettings recoverySettings)
    {
        if (!WasResumedRecently(recoverySettings)) return true;

        recoverySettings.Logger().LogWarning(
            "Consumption of queue {QueueName} was lost again within {RecentResumeWindow} of resuming it; the next attempt to resume waits {RetryDelay}",
            queueName,
            RabbitMqChannelRecoverySettings.RecentResumeWindow,
            _retryDelay);

        return await DelayAndBackOff(recoverySettings);
    }

    private bool WasResumedRecently(RabbitMqChannelRecoverySettings recoverySettings)
        => _lastResumedAt is { } lastResumedAt && recoverySettings.TimeProvider.GetElapsedTime(lastResumedAt) < RabbitMqChannelRecoverySettings.RecentResumeWindow;

    private async Task<bool> DelayAndBackOff(RabbitMqChannelRecoverySettings recoverySettings)
    {
        var delay = _retryDelay;
        _retryDelay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, recoverySettings.MaxRetryDelay.Ticks));

        return await Delay(delay, recoverySettings);
    }

    private async Task<bool> Delay(TimeSpan delay, RabbitMqChannelRecoverySettings recoverySettings)
    {
        try
        {
            await Task.Delay(delay, recoverySettings.TimeProvider, _stopped.Token);

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private bool WasConsumptionLostDuringRecovery(RabbitMqChannelRecoverySettings recoverySettings)
        => !_stopped.IsCancellationRequested
           && (Volatile.Read(ref _consumer) is { IsCancelledByBroker: true } || (Channel is { IsClosed: true } && (recoverySettings.IsConnectionOpen() || recoverySettings.ResumeAfterConnectionLoss)));

    private async Task DiscardCurrentChannel(RabbitMqChannelRecoverySettings recoverySettings)
    {
        if (Channel is null) return;

        var current = Channel;
        current.ChannelShutdownAsync -= OnChannelShutdown;
        Channel = null;
        ConsumerTag = null;

        var logger = recoverySettings.Logger();
        var release = ReleaseChannel(current, logger);

        try
        {
            await release.WaitAsync(_stopped.Token);
        }
        catch (OperationCanceledException) when (_stopped.IsCancellationRequested)
        {
            logger.LogWarning(
                "The consumer of queue {QueueName} was stopped while its broker-closed channel was being released; the channel is closed and disposed in the background " +
                "once the handlers still running on it have returned",
                queueName);
        }
    }

    private async Task ReleaseChannel(IChannel current, ILogger logger)
    {
        try
        {
            try
            {
                await current.CloseAsync();
            }
            catch (OperationInterruptedException exception)
            {
                logger.LogDebug(exception, "The channel of queue {QueueName} was already closed", queueName);
            }
            finally
            {
                await current.DisposeAsync();
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Releasing the channel of queue {QueueName} failed", queueName);
        }
    }

    private async Task<bool> ResumeUntilConsuming(RabbitMqChannelRecoverySettings recoverySettings)
    {
        var connectionClosedLogged = false;

        while (!_stopped.IsCancellationRequested)
        {
            try
            {
                var outcome = await Resume(recoverySettings);

                if (outcome != ResumeOutcome.ConnectionClosed) return outcome == ResumeOutcome.Resumed;

                _retryDelay = recoverySettings.RetryDelay;

                if (!connectionClosedLogged)
                {
                    recoverySettings.Logger().LogWarning(
                        "The connection consuming queue {QueueName} is closed; resuming consumption on a new channel is retried every {RetryDelay} until the connection is open again",
                        queueName,
                        recoverySettings.RetryDelay);

                    connectionClosedLogged = true;
                }

                if (!await Delay(recoverySettings.RetryDelay, recoverySettings)) return false;

                continue;
            }
            catch (Exception exception)
            {
                if (_stopped.IsCancellationRequested) return false;

                connectionClosedLogged = false;

                recoverySettings.Logger().LogWarning(
                    exception,
                    "Resuming consumption of queue {QueueName} failed and is retried after {RetryDelay}; the delay doubles after each failed attempt, up to {MaxRetryDelay}",
                    queueName,
                    _retryDelay,
                    recoverySettings.MaxRetryDelay);
            }

            if (!await DelayAndBackOff(recoverySettings)) return false;
        }

        return false;
    }

    private async Task<ResumeOutcome> Resume(RabbitMqChannelRecoverySettings recoverySettings)
    {
        await _gate.WaitAsync();

        try
        {
            if (_stopped.IsCancellationRequested) return ResumeOutcome.Stopped;

            await DiscardCurrentChannel(recoverySettings);

            if (_stopped.IsCancellationRequested) return ResumeOutcome.Stopped;

            var next = await recoverySettings.ReopenChannel(_stopped.Token);

            if (next is null) return ResumeOutcome.ConnectionClosed;

            ConsumerTag = await StartConsumingOn(next);
            Channel = next;
            _lastResumedAt = recoverySettings.TimeProvider.GetTimestamp();
            recoverySettings.Logger().LogInformation("Consumption of queue {QueueName} resumed on a new channel", queueName);

            return ResumeOutcome.Resumed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<string> Consume(IChannel target, CancellationToken cancellationToken)
    {
        var consumer = new RabbitMqBrokerCancellableConsumer(target, OnConsumerCancelledByBroker);
        Volatile.Write(ref _consumer, consumer);

        return _startConsuming!(target, consumer, cancellationToken);
    }

    private async Task<string> StartConsumingOn(IChannel next)
    {
        try
        {
            next.ChannelShutdownAsync += OnChannelShutdown;
            _stopped.Token.ThrowIfCancellationRequested();

            var consumerTag = await Consume(next, _stopped.Token);
            _stopped.Token.ThrowIfCancellationRequested();

            return consumerTag;
        }
        catch
        {
            next.ChannelShutdownAsync -= OnChannelShutdown;
            await Discard(next);
            throw;
        }
    }

    private static async Task Discard(IChannel channelToDiscard)
    {
        try
        {
            await channelToDiscard.CloseAsync();
        }
        catch
        {
            /* any failure to close is ignored; the channel is disposed below either way */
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

    private enum ResumeOutcome
    {
        Resumed,
        ConnectionClosed,
        Stopped
    }
}
