namespace Flowly.RabbitMQ;

internal sealed class RabbitMqStreamResumeOffset(object startOffset)
{
    private readonly Lock _lock = new();
    private long? _highestHandedOver;
    private long? _lowestNotHandedOver;

    public IDictionary<string, object?> ConsumeArguments()
    {
        lock (_lock)
        {
            var offset = NextOffset();

            if (offset is long resumeAt)
            {
                _highestHandedOver = resumeAt - 1;
                _lowestNotHandedOver = null;
            }

            return new Dictionary<string, object?> { [StreamOffsetHeader.Name] = offset };
        }
    }

    public void HandedOver(long offset)
    {
        lock (_lock)
        {
            if (_highestHandedOver is null || offset > _highestHandedOver)
                _highestHandedOver = offset;
        }
    }

    public void NotHandedOver(long offset)
    {
        lock (_lock)
        {
            if (_lowestNotHandedOver is null || offset < _lowestNotHandedOver)
                _lowestNotHandedOver = offset;
        }
    }

    private object NextOffset()
    {
        if (_lowestNotHandedOver is { } lowestNotHandedOver)
            return _highestHandedOver is { } highest ? Math.Min(lowestNotHandedOver, highest + 1) : lowestNotHandedOver;

        return _highestHandedOver is { } highestHandedOver ? highestHandedOver + 1 : startOffset;
    }
}
