using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Session;

public enum CanSessionDiagnosticCode
{
    WallClockMovedBackward,
    WallClockJumped,
    MonotonicClockMovedBackward,
    SystemSuspendOrResume,
    DeviceDropsReported,
    DeviceErrorFrameReported,
    DriverOverflowReported,
    ApplicationQueueOverflow,
    CompleteSubscriptionOverflow,
    DeviceDisconnected,
    BufferedFramesDiscardedAfterDisconnect,
    ChannelFaulted,
    DeviceTimestampUnavailable,
    DeviceTimestampContinuityLost,
    RecordingFailed,
    RecordingBacklog,
    RecordingBacklogRecovered,
}

public sealed record CanSessionDiagnostic(
    CanSessionDiagnosticCode Code,
    string DiagnosticMessage,
    DateTimeOffset ObservedAt,
    Guid? RecordingId = null,
    DateTimeOffset? LastSuccessfulWriteAt = null,
    string? MissingRange = null)
{
    public bool RequiresAcknowledgement => Code != CanSessionDiagnosticCode.RecordingBacklogRecovered;
}

public sealed class HostClockContinuityMonitor
{
    private readonly object _gate = new();
    private readonly long _frequency;
    private readonly TimeSpan _jumpThreshold;
    private long? _sessionStartCaptureSequence;

    public HostClockContinuityMonitor(
        long monotonicFrequency,
        TimeSpan? jumpThreshold = null)
    {
        if (monotonicFrequency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(monotonicFrequency));
        }

        _frequency = monotonicFrequency;
        _jumpThreshold = jumpThreshold ?? TimeSpan.FromSeconds(2);
    }

    public bool TimeContinuityLost { get; private set; }

    public IReadOnlyList<CanSessionDiagnostic> Observe(HostTimeSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (_gate)
        {
            if (_sessionStartCaptureSequence is null)
            {
                _sessionStartCaptureSequence = sample.CaptureSequence;
                return Array.Empty<CanSessionDiagnostic>();
            }

            if (sample.Predecessor is not { } predecessor ||
                predecessor.CaptureSequence < _sessionStartCaptureSequence)
            {
                return Array.Empty<CanSessionDiagnostic>();
            }

            var diagnostics = new List<CanSessionDiagnostic>();
            var wallDelta = sample.LocalTimestamp - predecessor.LocalTimestamp;
            var monotonicTickDelta = sample.MonotonicTicks - predecessor.MonotonicTicks;
            var monotonicDelta = TimeSpan.FromSeconds((double)monotonicTickDelta / _frequency);

            if (wallDelta < TimeSpan.Zero)
            {
                diagnostics.Add(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.WallClockMovedBackward,
                    "The host wall clock moved backward.",
                    sample.LocalTimestamp));
            }

            if ((wallDelta - monotonicDelta).Duration() >= _jumpThreshold)
            {
                diagnostics.Add(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.WallClockJumped,
                    "The host wall clock changed independently of the monotonic clock.",
                    sample.LocalTimestamp));
            }

            if (monotonicTickDelta < 0)
            {
                TimeContinuityLost = true;
                diagnostics.Add(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.MonotonicClockMovedBackward,
                    "The host monotonic clock moved backward.",
                    sample.LocalTimestamp));
            }

            return diagnostics;
        }
    }

    public CanSessionDiagnostic ReportTimeContinuityLost(
        CanSessionDiagnosticCode reason,
        DateTimeOffset observedAt)
    {
        if (reason != CanSessionDiagnosticCode.SystemSuspendOrResume)
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        lock (_gate)
        {
            TimeContinuityLost = true;
            return new CanSessionDiagnostic(
                reason,
                "System suspend or resume invalidated online time continuity.",
                observedAt);
        }
    }
}
