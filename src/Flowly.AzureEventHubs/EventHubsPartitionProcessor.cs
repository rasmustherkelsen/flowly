using Azure.Messaging.EventHubs;
using Flowly.Transport;

namespace Flowly.AzureEventHubs;

internal sealed class EventHubsPartitionProcessor<TMessage>(string eventHubName) : IMessageBusProcessor<TMessage>
{
    private const long NothingDispatched = long.MinValue;

    private readonly AsyncEventHandlerList<Func<IReceivedMessage<TMessage>, CancellationToken, Task>> _messageHandlers = new();
    private readonly AsyncEventHandlerList<Func<ErrorDetails, Task>> _errorHandlers = new();
    private readonly CancellationTokenSource _released = new();
    private long _lastDispatchedSequenceNumber = NothingDispatched;
    private volatile bool _stopped;

    public event Func<IReceivedMessage<TMessage>, CancellationToken, Task> ProcessMessage
    {
        add => _messageHandlers.Add(value);
        remove => _messageHandlers.Remove(value);
    }

    public event Func<ErrorDetails, Task> ProcessError
    {
        add => _errorHandlers.Add(value);
        remove => _errorHandlers.Remove(value);
    }

    public long? LastDispatchedSequenceNumber => Interlocked.Read(ref _lastDispatchedSequenceNumber) is var sequenceNumber && sequenceNumber != NothingDispatched ? sequenceNumber : null;

    public Task StartProcessingMessages(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopProcessing(CancellationToken cancellationToken)
    {
        _stopped = true;

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _stopped = true;

        return ValueTask.CompletedTask;
    }

    public void Release() => _released.Cancel();

    public async Task Dispatch(IReadOnlyList<EventData> events, CancellationToken cancellationToken)
    {
        if (_stopped)
        {
            await WaitUntilReleased(cancellationToken);

            return;
        }

        foreach (var eventData in events)
        {
            await DispatchEvent(eventData, cancellationToken);
        }
    }

    public async Task RaiseError(Exception exception)
    {
        var errorDetails = new ErrorDetails(exception, eventHubName);
        foreach (var handler in _errorHandlers.Snapshot)
        {
            await handler(errorDetails);
        }
    }

    private async Task DispatchEvent(EventData eventData, CancellationToken cancellationToken)
    {
        try
        {
            var receivedMessage = new EventHubsReceivedMessage<TMessage>(eventData);
            foreach (var handler in _messageHandlers.Snapshot)
            {
                await handler(receivedMessage, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await RaiseError(exception);
        }

        Interlocked.Exchange(ref _lastDispatchedSequenceNumber, eventData.SequenceNumber);
    }

    private async Task WaitUntilReleased(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _released.Token);

        try
        {
            await Task.Delay(Timeout.Infinite, linked.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
