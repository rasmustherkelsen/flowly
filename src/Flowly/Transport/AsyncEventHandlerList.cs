namespace Flowly.Transport;

internal sealed class AsyncEventHandlerList<THandler> where THandler : class
{
    private readonly Lock _lock = new();
    private volatile THandler[] _handlers = [];

    public THandler[] Snapshot => _handlers;

    public void Add(THandler? handler)
    {
        if (handler is null)
        {
            return;
        }

        lock (_lock)
        {
            var current = _handlers;
            var updated = new THandler[current.Length + 1];
            Array.Copy(current, updated, current.Length);
            updated[current.Length] = handler;
            _handlers = updated;
        }
    }

    public void Remove(THandler? handler)
    {
        if (handler is null)
        {
            return;
        }

        lock (_lock)
        {
            var current = _handlers;
            var index = Array.IndexOf(current, handler);
            if (index < 0)
            {
                return;
            }

            if (current.Length == 1)
            {
                _handlers = [];
                return;
            }

            var updated = new THandler[current.Length - 1];
            if (index > 0)
            {
                Array.Copy(current, 0, updated, 0, index);
            }

            if (index < current.Length - 1)
            {
                Array.Copy(current, index + 1, updated, index, current.Length - index - 1);
            }

            _handlers = updated;
        }
    }
}
