using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Virtual;

public sealed class FakeHostClock : IHostClock
{
    private readonly object _gate = new();
    private DateTimeOffset _timestamp;
    private long _monotonicTicks;

    public FakeHostClock(
        DateTimeOffset? initialTimestamp = null,
        long initialMonotonicTicks = 0,
        long monotonicFrequency = TimeSpan.TicksPerSecond)
    {
        if (monotonicFrequency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(monotonicFrequency));
        }

        _timestamp = initialTimestamp ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        _monotonicTicks = initialMonotonicTicks;
        MonotonicFrequency = monotonicFrequency;
    }

    public long MonotonicFrequency { get; }

    public HostTimeSample Capture()
    {
        lock (_gate)
        {
            return new HostTimeSample(_timestamp, _monotonicTicks);
        }
    }

    public void Advance(TimeSpan elapsed)
    {
        lock (_gate)
        {
            _timestamp += elapsed;
            _monotonicTicks += ToMonotonicTicks(elapsed);
        }
    }

    public void MoveWallClock(TimeSpan offset)
    {
        lock (_gate)
        {
            _timestamp += offset;
        }
    }

    public void MoveMonotonicTicks(long offset)
    {
        lock (_gate)
        {
            _monotonicTicks += offset;
        }
    }

    private long ToMonotonicTicks(TimeSpan elapsed) =>
        checked((long)Math.Round(elapsed.TotalSeconds * MonotonicFrequency));
}
