using System.Diagnostics;

namespace CanDataAnalyse.Devices.Time;

public sealed record HostTimeSample(DateTimeOffset LocalTimestamp, long MonotonicTicks);

public interface IHostClock
{
    long MonotonicFrequency { get; }

    HostTimeSample Capture();
}

public sealed class SystemHostClock : IHostClock
{
    public long MonotonicFrequency => Stopwatch.Frequency;

    public HostTimeSample Capture() => new(DateTimeOffset.Now, Stopwatch.GetTimestamp());
}
