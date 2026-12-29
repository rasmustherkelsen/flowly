using System.Diagnostics;
using System.Threading.Channels;
using Flowly.MessageInfrastructure.Model;
using Flowly.MessageInfrastructure.StreamPartitions;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flowly.MessageInfrastructure.BackgroundServices;

/// <summary>
///     Accumulates batches from a single <see cref="IMessageBusProcessor{TMessage}" /> and runs them through the
///     handler with in-process retry, halt-on-exhaustion, and checkpoint semantics. One instance per partition —
///     <see cref="MessageStreamProcessingBackgroundService{TMessage,THandler}" /> creates exactly one with
///     <c>partition: null</c>; <see cref="PartitionedMessageStreamProcessingBackgroundService{TMessage,THandler}" />
///     creates one per partition currently owned by this process. Batches never mix partitions — this is what
///     preserves per-partition ordering guarantees at the handler's <see cref="IMessageStreamContext{T}" />.
///     <para>
///         A batch that exhausts its in-process retries is held, not dropped: the runner stays alive, keeps the failed batch and its
///         processor, and waits for <see cref="Resume" />. Meanwhile it reads nothing from its bounded buffer, so the buffer fills and
///         the processor's <see cref="IMessageBusProcessor{TMessage}.ProcessMessage" /> delegate stops completing — the transport awaits
///         it, stops receiving, and the broker keeps the rest of the stream. <see cref="Resume" /> re-runs the held batch in place with
///         a fresh set of retries. Cancelling the token passed to <see cref="Run" /> ends a held runner.
///     </para>
/// </summary>
internal sealed class StreamPartitionRunner<TMessage, THandler>(
    IMessageBusProcessor<TMessage> processor,
    int? partition,
    string handlerName,
    string queueName,
    string consumerName,
    int maxMessagesBeforeProcessing,
    TimeSpan maxWaitTime,
    int maxRetries,
    int retryDelaySeconds,
    string messagingSystem,
    IServiceScopeFactory serviceScopeFactory,
    ILogger logger,
    IHandlerInstrumentation handlerInstrumentation,
    StreamPartitionStateSession stateSession,
    IStreamPartitionResumeRegistry resumeRegistry) : IResumableStreamPartition
    where TMessage : class
    where THandler : MessageStreamHandler<TMessage>
{
    private readonly Channel<IReceivedMessage<TMessage>> _buffer = Channel.CreateBounded<IReceivedMessage<TMessage>>(
        new BoundedChannelOptions(Math.Max(1, maxMessagesBeforeProcessing))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });

    private readonly Lock _resumeLock = new();
    private TaskCompletionSource? _resumeSignal;

    public async Task Run(CancellationToken stoppingToken)
    {
        using var resumeRegistration = resumeRegistry.Register(new StreamPartitionKey(queueName, consumerName, partition), this);

        processor.ProcessMessage += (receivedMessage, transportToken) => Buffer(receivedMessage, transportToken, stoppingToken);

        processor.ProcessError += errorDetails =>
        {
            logger.LogError(errorDetails.Exception, "{HandlerName} stream transport error on queue '{QueueName}' partition {Partition}", handlerName, queueName, partition);
            return Task.CompletedTask;
        };

        await processor.StartProcessingMessages(stoppingToken);
        logger.LogInformation("{HandlerName} waiting for stream messages on queue '{QueueName}' partition {Partition}", handlerName, queueName, partition);

        var batch = new List<IReceivedMessage<TMessage>>(Math.Min(Math.Max(1, maxMessagesBeforeProcessing), 256));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                batch.Clear();
                await AccumulateBatch(batch, stoppingToken);
                if (batch.Count == 0) continue;

                handlerInstrumentation.RecordReceived(handlerName, queueName, batch.Count);

                var progress = new BatchProgress();
                while (await ProcessBatch(batch, progress, stoppingToken) is { } resumed)
                {
                    await HoldUntilResumed(resumed, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Unexpected error in stream message processing loop for queue '{QueueName}' partition {Partition}", queueName, partition);
            }
        }
    }

    public bool Resume()
    {
        TaskCompletionSource? resumeSignal;
        lock (_resumeLock)
        {
            resumeSignal = _resumeSignal;
            if (resumeSignal is null) return false;

            _resumeSignal = null;
            stateSession.Resumed();
        }

        resumeSignal.TrySetResult();

        return true;
    }

    public Task StopProcessing(CancellationToken cancellationToken) => processor.StopProcessing(cancellationToken);

    public ValueTask DisposeAsync() => processor.DisposeAsync();

    private Task Buffer(IReceivedMessage<TMessage> receivedMessage, CancellationToken transportToken, CancellationToken stoppingToken)
        => _buffer.Writer.TryWrite(receivedMessage) ? Task.CompletedTask : BufferWhenThereIsRoom(receivedMessage, transportToken, stoppingToken);

    private async Task BufferWhenThereIsRoom(IReceivedMessage<TMessage> receivedMessage, CancellationToken transportToken, CancellationToken stoppingToken)
    {
        using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, transportToken);

        try
        {
            await _buffer.Writer.WriteAsync(receivedMessage, writeCts.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private Task HaltPartition(Exception failure)
    {
        var resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_resumeLock)
        {
            _resumeSignal = resumeSignal;
            stateSession.Halted(failure);
        }

        return resumeSignal.Task;
    }

    private async Task HoldUntilResumed(Task resumed, CancellationToken stoppingToken)
    {
        try
        {
            await resumed.WaitAsync(stoppingToken);
        }
        finally
        {
            lock (_resumeLock)
            {
                if (_resumeSignal is not null && ReferenceEquals(_resumeSignal.Task, resumed))
                    _resumeSignal = null;
            }
        }
    }

    private async Task AccumulateBatch(List<IReceivedMessage<TMessage>> batch, CancellationToken stoppingToken)
    {
        batch.Add(await _buffer.Reader.ReadAsync(stoppingToken));

        if (maxMessagesBeforeProcessing <= 1)
            return;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeoutCts.CancelAfter(maxWaitTime);

        try
        {
            while (batch.Count < maxMessagesBeforeProcessing)
            {
                batch.Add(await _buffer.Reader.ReadAsync(timeoutCts.Token));
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task<Task?> ProcessBatch(IReadOnlyList<IReceivedMessage<TMessage>> batch, BatchProgress progress, CancellationToken stoppingToken)
    {
        var links = handlerInstrumentation.IsEnabled ? BuildActivityLinks(batch) : [];
        var startTimestamp = Stopwatch.GetTimestamp();
        using var activity = handlerInstrumentation.StartHandling(handlerName, queueName, messagingSystem, batch[0].Properties, links);

        if (!progress.Handled)
        {
            var handlerHalted = await RunWithRetries(activity, () => HandleBatch(batch, stoppingToken), handlerFailed: true, "handling", batch.Count, stoppingToken);
            if (handlerHalted is not null) return handlerHalted;

            progress.Handled = true;
        }

        var completionHalted = await RunWithRetries(activity, () => CompleteBatch(batch, progress, stoppingToken), handlerFailed: false, "completion", batch.Count, stoppingToken);
        if (completionHalted is not null) return completionHalted;

        var checkpointHalted = await RunWithRetries(activity, () => SaveCheckpointIfPresent(batch, stoppingToken), handlerFailed: false, "checkpoint save", batch.Count, stoppingToken);
        if (checkpointHalted is not null) return checkpointHalted;

        activity.MarkSucceeded();
        handlerInstrumentation.RecordSucceeded(handlerName, queueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, batch.Count);
        logger.LogInformation("{HandlerName} completed {Count} stream messages (partition {Partition})", handlerName, batch.Count, partition);
        return null;
    }

    private async Task HandleBatch(IReadOnlyList<IReceivedMessage<TMessage>> batch, CancellationToken stoppingToken)
    {
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var messageHandler = scope.ServiceProvider.GetRequiredService<THandler>();
        var bodies = new TMessage[batch.Count];
        var properties = new MessageProperties[batch.Count];

        for (var i = 0; i < batch.Count; i++)
        {
            var item = batch[i];
            bodies[i] = item.Body;
            properties[i] = item.Properties;
        }

        await messageHandler.Handle(new MessageStreamContext<TMessage>(bodies, stoppingToken, partition, properties));
    }

    private static IReadOnlyList<ActivityLink> BuildActivityLinks(IReadOnlyList<IReceivedMessage<TMessage>> batch)
    {
        List<ActivityLink>? links = null;

        for (var i = 0; i < batch.Count; i++)
        {
            var context = ActivityContextParser.Parse(batch[i].Properties);
            if (context == default)
            {
                continue;
            }

            links ??= new List<ActivityLink>(batch.Count);
            links.Add(new ActivityLink(context));
        }

        return links ?? (IReadOnlyList<ActivityLink>)[];
    }

    private async Task CompleteBatch(IReadOnlyList<IReceivedMessage<TMessage>> batch, BatchProgress progress, CancellationToken stoppingToken)
    {
        while (progress.Completed < batch.Count)
        {
            await batch[progress.Completed].Complete(stoppingToken);
            progress.Completed++;
        }
    }

    private async Task<Task?> RunWithRetries(Activity? activity, Func<Task> step, bool handlerFailed, string stepDescription, int batchCount, CancellationToken stoppingToken)
    {
        for (var attempt = 0;; attempt++)
        {
            try
            {
                await step();
                return null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                if (attempt < maxRetries)
                {
                    activity.MarkRetried();
                    handlerInstrumentation.RecordRetried(handlerName, queueName, batchCount);
                    logger.LogWarning(e, "{HandlerName} stream batch {Step} failed, retrying in-process (attempt {Next}/{Max}) — messages are not re-published",
                        handlerName, stepDescription, attempt + 1, maxRetries);

                    if (retryDelaySeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(retryDelaySeconds), stoppingToken);

                    continue;
                }

                var failure = handlerFailed
                    ? e
                    : new StreamBatchAcknowledgementException($"The handler succeeded but the batch {stepDescription} failed: {e.Message}", e);

                var resumed = HaltPartition(failure);
                activity.MarkHalted(failure.Message);
                handlerInstrumentation.RecordHalted(handlerName, queueName, failure.Message);

                if (handlerFailed)
                {
                    logger.LogCritical(e,
                        "{HandlerName} exhausted {MaxRetries} in-process retries on stream queue '{QueueName}' partition {Partition} — halting consumption. " +
                        "The failed batch is held and not acknowledged, the stream offset will not advance past it, and no further messages will be processed " +
                        "or dropped: the transport stops receiving and the broker keeps the rest of the stream. The partition stays halted until it is " +
                        "resumed (the held batch is then run again) or revoked, or the process stops (the batch is then replayed from the stored position).",
                        handlerName, maxRetries, queueName, partition);
                }
                else
                {
                    logger.LogCritical(e,
                        "{HandlerName} handled a batch on stream queue '{QueueName}' partition {Partition} but its {Step} still failed after {MaxRetries} in-process retries — halting consumption. " +
                        "The handler is not run again for this batch on a resume, only the acknowledgement and the checkpoint save are repeated. The stream offset " +
                        "does not advance past the batch and no further messages are processed or dropped: the transport stops receiving and the broker keeps " +
                        "the rest of the stream. The partition stays halted until it is resumed or revoked, or the process stops (the batch is then replayed " +
                        "from the stored position, so the handler sees it again).",
                        handlerName, queueName, partition, stepDescription, maxRetries);
                }

                return resumed;
            }
        }
    }

    private async Task SaveCheckpointIfPresent(IReadOnlyList<IReceivedMessage<TMessage>> batch, CancellationToken cancellationToken)
    {
        var lastOffset = batch[^1].Properties.StreamOffset;
        if (lastOffset is null) return;

        await MessageStreamCheckpointHelper.SaveStreamPositionIfPresent<TMessage>(
            serviceScopeFactory, consumerName, partition, lastOffset.Value, handlerName, queueName, handlerInstrumentation, cancellationToken);
    }

    private sealed class BatchProgress
    {
        public bool Handled { get; set; }
        public int Completed { get; set; }
    }
}
