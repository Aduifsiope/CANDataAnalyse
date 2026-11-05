namespace CanDataAnalyse.Devices.Tests.Injection;

internal sealed class ManualInjectionTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = new();
    private long _ticks;
    private readonly TaskCompletionSource _deadlineCreated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Action? BeforeDeadlineTimer { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() { lock (_gate) return _ticks; }
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    public Task WaitForDeadlineAsync() => _deadlineCreated.Task.WaitAsync(TimeSpan.FromSeconds(3));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime == TimeSpan.FromSeconds(1)) BeforeDeadlineTimer?.Invoke();
        ManualTimer timer;
        lock (_gate)
        {
            timer = new(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
        }
        if (dueTime == TimeSpan.FromSeconds(1)) _deadlineCreated.TrySetResult();
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        ManualTimer[] due;
        lock (_gate)
        {
            _ticks += duration.Ticks;
            due = _timers.Where(timer => timer.DueAt <= _ticks).ToArray();
            foreach (var timer in due) timer.DueAt = long.MaxValue;
        }
        foreach (var timer in due) timer.Fire();
    }

    private sealed class ManualTimer(ManualInjectionTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public long DueAt { get; set; } = long.MaxValue;
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                if (_disposed) return false;
                if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("Only one-shot timers are used by these tests.");
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                return true;
            }
        }

        public void Fire()
        {
            lock (owner._gate) { if (_disposed) return; }
            callback(state);
        }

        public void Dispose() { lock (owner._gate) { _disposed = true; owner._timers.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
