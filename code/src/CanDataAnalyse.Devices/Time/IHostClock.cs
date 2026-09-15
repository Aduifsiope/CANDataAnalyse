using System.Diagnostics;

namespace CanDataAnalyse.Devices.Time;

public sealed record HostTimeSample(
    DateTimeOffset LocalTimestamp,
    long MonotonicTicks,
    long CaptureSequence,
    HostTimeSamplePredecessor? Predecessor = null);

public readonly record struct HostTimeSamplePredecessor(
    DateTimeOffset LocalTimestamp,
    long MonotonicTicks,
    long CaptureSequence);

public interface IHostClock
{
    long MonotonicFrequency { get; }

    HostTimeSample Capture();
}

public sealed class SystemHostClock : IHostClock
{
    private readonly object _gate = new();
    private long _captureSequence;
    private HostTimeSample? _lastCapture;

    public long MonotonicFrequency => Stopwatch.Frequency;

    public HostTimeSample Capture()
    {
        lock (_gate)
        {
            var sample = new HostTimeSample(
                DateTimeOffset.Now,
                Stopwatch.GetTimestamp(),
                ++_captureSequence,
                CreatePredecessor(_lastCapture));
            _lastCapture = sample;
            return sample;
        }
    }

    private static HostTimeSamplePredecessor? CreatePredecessor(HostTimeSample? sample) =>
        sample is null
            ? null
            : new HostTimeSamplePredecessor(
                sample.LocalTimestamp,
                sample.MonotonicTicks,
                sample.CaptureSequence);
}
