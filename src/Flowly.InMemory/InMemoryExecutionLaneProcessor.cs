using System.Threading.Channels;
using Flowly.Transport;

namespace Flowly.InMemory;

internal class InMemoryExecutionLaneProcessor(Channel<InMemoryEnvelope> laneChannel, string queueName) : IExecutionLaneProcessor
{
    private readonly AsyncEventHandlerList<Func<ErrorDetails, Task>> _processErrorHandlers = new();
    private readonly AsyncEventHandlerList<Func<IReceivedMessage, CancellationToken, Task>> _processMessageHandlers = new();
    private CancellationTokenSource? _cts;
    private Task? _processingTask;

    public event Func<IReceivedMessage, CancellationToken, Task>? ProcessMessage
    {
        add => _processMessageHandlers.Add(value);
        remove => _processMessageHandlers.Remove(value);
    }

    public event Func<ErrorDetails, Task>? ProcessError
    {
        add => _processErrorHandlers.Add(value);
        remove => _processErrorHandlers.Remove(value);
    }

    public Task StartProcessing(CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _processingTask = RunAsync(_cts.Token);
        return Task.CompletedTask;
    }

    public async Task StopProcessing(CancellationToken cancellationToken = default)
    {
        if (_cts is not null)
            await _cts.CancelAsync();

        if (_processingTask is not null)
            try
            {
                await _processingTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                /* expected on shutdown */
            }
    }

    public ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var envelope in laneChannel.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    var received = new InMemoryUntypedReceivedMessage(envelope);

                    foreach (var handler in _processMessageHandlers.Snapshot)
                    {
                        await handler(received, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    var error = new ErrorDetails(ex, queueName);
                    foreach (var handler in _processErrorHandlers.Snapshot)
                    {
                        await handler(error).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            /* expected on shutdown */
        }
    }
}
