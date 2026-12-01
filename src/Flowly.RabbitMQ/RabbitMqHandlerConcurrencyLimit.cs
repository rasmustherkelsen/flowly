namespace Flowly.RabbitMQ;

internal sealed class RabbitMqHandlerConcurrencyLimit(int maxConcurrentCalls)
{
    private readonly SemaphoreSlim _slots = new(Math.Max(1, maxConcurrentCalls));
    private readonly CancellationTokenSource _stopped = new();

    public async Task<bool> TryEnter(CancellationToken cancellationToken)
    {
        if (_slots.Wait(0)) return true;

        using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopped.Token);

        try
        {
            await _slots.WaitAsync(waitCancellation.Token).ConfigureAwait(false);

            return true;
        }
        catch (OperationCanceledException) when (waitCancellation.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Exit() => _slots.Release();

    public void Stop() => _stopped.Cancel();
}
