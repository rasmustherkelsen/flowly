namespace Flowly.Jobs.Tests.Fakes;

internal sealed class VirtualTimeProvider : TimeProvider
{
    private readonly List<PeriodicVirtualTimer> _periodicTimers = [];
    private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

    public override DateTimeOffset GetUtcNow() => _start.AddTicks(Interlocked.Read(ref _timestamp));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (period != Timeout.InfiniteTimeSpan)
        {
            var periodicTimer = new PeriodicVirtualTimer(callback, state);
            _periodicTimers.Add(periodicTimer);

            return periodicTimer;
        }

        Interlocked.Add(ref _timestamp, dueTime.Ticks);
        ThreadPool.QueueUserWorkItem(_ => callback(state));

        return new ElapsedTimer();
    }

    public void Advance(TimeSpan elapsed)
    {
        Interlocked.Add(ref _timestamp, elapsed.Ticks);

        foreach (var periodicTimer in _periodicTimers)
        {
            periodicTimer.Fire();
        }
    }

    private sealed class PeriodicVirtualTimer(TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;

        public void Fire()
        {
            if (!_disposed)
                callback(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => !_disposed;

        public void Dispose() => _disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ElapsedTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
