using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.StreamPartitions;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.MessageInfrastructure.BackgroundServices;

/// <summary>
///     Supervises one <see cref="StreamPartitionRunner{TMessage,THandler}" /> per partition currently owned by this
///     process, starting and stopping them as <see cref="IPartitionedStreamConsumer{TMessage}" /> reports ownership
///     changes. A halted partition (retries exhausted) only holds that partition — its runner keeps the failed batch and
///     applies backpressure until it is resumed or revoked, while the others, and the service itself, keep running, since
///     partitions are independent logs. A runner is always cancelled before its processor is stopped, so a runner held by
///     backpressure cannot keep the transport from stopping. Records the state of every partition this process
///     owns (running, waiting for an unresolved start position, halted) into the <see cref="IStreamPartitionStateRegistry" />;
///     the transport only reports assignment and revocation. A revocation of a partition without a loop (it never became assigned) removes only the waiting entry this service
///     recorded for it, so a late revoke cannot delete the entry of a newer assignment. A stop that begins while the consumer is
///     being created or started still stops it: a consumer created after the stop began is disposed without being started, and
///     a consumer that is starting is told to cancel its start and is stopped once its start has returned.
/// </summary>
internal sealed class PartitionedMessageStreamProcessingBackgroundService<TMessage, THandler>(
    IMessageBusClientRegistry clientRegistry,
    PartitionedMessageStreamHandlerSettings<TMessage, THandler> handlerSettings,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<PartitionedMessageStreamProcessingBackgroundService<TMessage, THandler>> logger,
    IHandlerInstrumentation handlerInstrumentation,
    IStreamPartitionStateRegistry stateRegistry,
    IStreamPartitionResumeRegistry resumeRegistry) : MessageProcessingBackgroundServiceBase<TMessage>
    where TMessage : class
    where THandler : MessageStreamHandler<TMessage>
{
    private readonly StreamPartitionStateReporter _stateReporter = new(
        stateRegistry, handlerInstrumentation, handlerSettings.HandlerName, handlerSettings.QueueName, handlerSettings.ConsumerName);

    private readonly Dictionary<int, ActiveRunner> _activeRunners = new();
    private readonly Dictionary<int, long> _waitingVersions = new();
    private readonly HashSet<int> _initializedPartitions = new();
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _startupCancellation = new();
    private readonly TaskCompletionSource _consumerStartCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IPartitionedStreamConsumer<TMessage>? _consumer;
    private bool _stopping;
    private bool _consumerStartReturned;
    private bool _consumerStopDeferred;
    private CancellationToken _stoppingToken;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        var partitionedClient = clientRegistry.GetClient<IPartitionedStreamCapableMessageBusClient>(handlerSettings.ProviderName);

        var transportClient = clientRegistry.GetTransportClient(handlerSettings.ProviderName);
        var messagingSystem = transportClient.MessagingSystem;
        var startOffsetResolver = transportClient as IStreamStartOffsetResolver;
        MessageStreamCheckpointHelper.ThrowIfCheckpointRegisteredForInMemory<TMessage>(serviceScopeFactory, messagingSystem);

        var consumer = await partitionedClient.CreatePartitionedStreamConsumer<TMessage>(
            handlerSettings.QueueName,
            handlerSettings.PartitionCount,
            (partition, ct) => ResolveStartPosition(partition, startOffsetResolver, ct),
            new MessageBusProcessorOptions(handlerSettings.MaxMessagesBeforeProcessing, MessageBusReceiveMode.PeekLock)
            {
                ConsumerName = handlerSettings.ConsumerName
            },
            logger);

        if (!TryPublishConsumer(consumer))
        {
            await consumer.DisposeAsync();
            return;
        }

        using var startCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _startupCancellation.Token);

        try
        {
            consumer.PartitionAssigned += (partition, processor) =>
            {
                StartPartitionLoop(partition, processor, messagingSystem);
                return Task.CompletedTask;
            };

            consumer.PartitionRevoked += StopPartitionLoop;

            if (consumer is IStartPositionRetryingConsumer retryingConsumer)
                retryingConsumer.StartPositionResolutionExhausted += RecordWaiting;

            await consumer.StartProcessingMessages(startCancellation.Token);
        }
        catch (OperationCanceledException) when (_startupCancellation.IsCancellationRequested || stoppingToken.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            await CompleteConsumerStart(consumer);
        }

        logger.LogInformation("{HandlerName} waiting for partitioned stream messages on queue '{QueueName}' ({PartitionCount} partitions)",
            handlerSettings.HandlerName, handlerSettings.QueueName, handlerSettings.PartitionCount);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private bool TryPublishConsumer(IPartitionedStreamConsumer<TMessage> consumer)
    {
        lock (_lock)
        {
            if (_stopping)
                return false;

            _consumer = consumer;
            return true;
        }
    }

    private async Task CompleteConsumerStart(IPartitionedStreamConsumer<TMessage> consumer)
    {
        bool stopDeferred;
        lock (_lock)
        {
            _consumerStartReturned = true;
            stopDeferred = _consumerStopDeferred;
        }

        _consumerStartCompletion.TrySetResult();

        if (stopDeferred)
            await StopAndDisposeConsumer(consumer, CancellationToken.None);
    }

    private static async Task StopAndDisposeConsumer(IPartitionedStreamConsumer<TMessage> consumer, CancellationToken cancellationToken)
    {
        try
        {
            await consumer.StopProcessing(cancellationToken);
        }
        finally
        {
            await consumer.DisposeAsync();
        }
    }

    private bool ConsumerRetriesStartPosition()
    {
        lock (_lock)
        {
            return _consumer is IStartPositionRetryingConsumer;
        }
    }

    private async Task<StartPosition> ResolveStartPosition(int partition, IStreamStartOffsetResolver? startOffsetResolver, CancellationToken cancellationToken)
    {
        try
        {
            return await MessageStreamCheckpointHelper.ResolveStartPosition<TMessage>(
                serviceScopeFactory, handlerSettings.ConsumerName, partition, handlerSettings.StartPosition,
                handlerSettings.HandlerName, handlerSettings.QueueName, handlerInstrumentation, logger, cancellationToken,
                initializeCheckpoint: !IsCheckpointInitialized(partition), startOffsetResolver: startOffsetResolver,
                checkpointInitialized: () => MarkCheckpointInitialized(partition));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (!ConsumerRetriesStartPosition())
                RecordWaiting(partition, exception);

            throw;
        }
    }

    private void RecordWaiting(int partition, Exception exception)
    {
        lock (_lock)
        {
            if (_activeRunners.ContainsKey(partition))
                return;

            _waitingVersions[partition] = _stateReporter.Waiting(partition, exception).Version;
        }
    }

    private bool IsCheckpointInitialized(int partition)
    {
        lock (_lock)
        {
            return _initializedPartitions.Contains(partition);
        }
    }

    private void MarkCheckpointInitialized(int partition)
    {
        lock (_lock)
        {
            _initializedPartitions.Add(partition);
        }
    }

    private void StartPartitionLoop(int partition, IMessageBusProcessor<TMessage> processor, string messagingSystem)
    {
        lock (_lock)
        {
            if (_stopping)
                return;
        }

        var runner = new StreamPartitionRunner<TMessage, THandler>(
            processor,
            partition,
            handlerSettings.HandlerName,
            handlerSettings.QueueName,
            handlerSettings.ConsumerName,
            handlerSettings.MaxMessagesBeforeProcessing,
            handlerSettings.MaxWaitTime,
            handlerSettings.MaxRetries,
            handlerSettings.RetryDelaySeconds,
            messagingSystem,
            serviceScopeFactory,
            logger,
            handlerInstrumentation,
            _stateReporter.Running(partition),
            resumeRegistry);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stoppingToken);
        var runTask = runner.Run(cts.Token);
        var activeRunner = new ActiveRunner(runner, runTask, cts);

        bool stoppingMeanwhile;
        lock (_lock)
        {
            stoppingMeanwhile = _stopping;
            if (!stoppingMeanwhile)
            {
                _activeRunners[partition] = activeRunner;
                _waitingVersions.Remove(partition);
            }
        }

        if (stoppingMeanwhile)
        {
            _ = StopUnregisteredRunner(activeRunner);
            return;
        }

        _ = runTask.ContinueWith(_ =>
        {
            var stillCurrent = false;
            lock (_lock)
            {
                if (_activeRunners.TryGetValue(partition, out var current) && ReferenceEquals(current, activeRunner))
                {
                    _activeRunners.Remove(partition);
                    stillCurrent = true;
                }
            }

            // If the partition was revoked and reassigned before this continuation ran, `activeRunner` has already
            // been replaced in the dictionary by a newer instance — skip removal/disposal so we don't tear down
            // the currently-active runner for this partition (an ABA race between revoke and reassignment).
            if (stillCurrent)
                _ = DisposeEntry(activeRunner);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static async Task StopUnregisteredRunner(ActiveRunner entry)
    {
        await entry.Cts.CancelAsync();

        try
        {
            await entry.RunTask;
        }
        catch (OperationCanceledException)
        {
        }

        await DisposeEntry(entry);
    }

    private async Task StopPartitionLoop(int partition)
    {
        ActiveRunner? entry;
        long? waitingVersion = null;
        lock (_lock)
        {
            _activeRunners.Remove(partition, out entry);

            if (_waitingVersions.Remove(partition, out var recordedVersion))
                waitingVersion = recordedVersion;
        }

        _stateReporter.Revoked(partition, entry is null ? waitingVersion : null);

        if (entry is null) return;

        await entry.Cts.CancelAsync();
        try
        {
            await entry.RunTask;
        }
        catch (OperationCanceledException)
        {
        }

        await DisposeEntry(entry);
    }

    private static async Task DisposeEntry(ActiveRunner entry)
    {
        await entry.Runner.DisposeAsync();
        entry.Cts.Dispose();
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await StopRunnersAndConsumer(cancellationToken);
            await base.StopAsync(cancellationToken);
        }
        finally
        {
            _stateReporter.Stopped();
        }
    }

    private async Task StopRunnersAndConsumer(CancellationToken cancellationToken)
    {
        IPartitionedStreamConsumer<TMessage>? consumer;
        lock (_lock)
        {
            _stopping = true;
            consumer = _consumer;
        }

        await _startupCancellation.CancelAsync();

        var consumerStartReturned = consumer == null || await WaitForConsumerStartToReturn(cancellationToken);

        List<ActiveRunner> entries;
        lock (_lock)
        {
            entries = [.._activeRunners.Values];
            _activeRunners.Clear();
        }

        foreach (var entry in entries)
        {
            await entry.Cts.CancelAsync();

            try
            {
                await entry.RunTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            await entry.Runner.StopProcessing(cancellationToken);
            await DisposeEntry(entry);
        }

        if (consumer != null && TryTakeConsumerStop(consumerStartReturned))
            await StopAndDisposeConsumer(consumer, cancellationToken);
    }

    private bool TryTakeConsumerStop(bool waitedForStart)
    {
        lock (_lock)
        {
            if (waitedForStart || _consumerStartReturned)
                return true;

            _consumerStopDeferred = true;
            return false;
        }
    }

    private async Task<bool> WaitForConsumerStartToReturn(CancellationToken cancellationToken)
    {
        try
        {
            await _consumerStartCompletion.Task.WaitAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private sealed record ActiveRunner(StreamPartitionRunner<TMessage, THandler> Runner, Task RunTask, CancellationTokenSource Cts);
}
