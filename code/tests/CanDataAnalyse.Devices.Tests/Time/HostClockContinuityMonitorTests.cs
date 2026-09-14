using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Tests.Time;

public sealed class HostClockContinuityMonitorTests
{
    [Test]
    public void WallClockJumpProducesDiagnosticWithoutLosingTimeIntegrity()
    {
        var monitor = new HostClockContinuityMonitor(TimeSpan.TicksPerSecond);
        monitor.Observe(new HostTimeSample(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            0));

        var diagnostics = monitor.Observe(new HostTimeSample(
            new DateTimeOffset(2026, 1, 1, 0, 0, 10, TimeSpan.Zero),
            TimeSpan.TicksPerSecond));

        Assert.Multiple(() =>
        {
            Assert.That(diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.WallClockJumped));
            Assert.That(monitor.TimeContinuityLost, Is.False);
        });
    }

    [Test]
    public void MonotonicClockMovingBackwardLatchesTimeContinuityLoss()
    {
        var monitor = new HostClockContinuityMonitor(TimeSpan.TicksPerSecond);
        var timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        monitor.Observe(new HostTimeSample(timestamp, 100));

        var diagnostics = monitor.Observe(new HostTimeSample(timestamp.AddSeconds(1), 99));

        Assert.Multiple(() =>
        {
            Assert.That(diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
            Assert.That(monitor.TimeContinuityLost, Is.True);
        });
    }
}
