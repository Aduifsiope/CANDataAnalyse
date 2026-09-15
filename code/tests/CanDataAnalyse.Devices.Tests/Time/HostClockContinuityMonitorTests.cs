using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Time;

public sealed class HostClockContinuityMonitorTests
{
    [Test]
    public void WallClockJumpProducesDiagnosticWithoutLosingTimeIntegrity()
    {
        var clock = new FakeHostClock();
        var monitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        monitor.Observe(clock.Capture());
        clock.Advance(TimeSpan.FromSeconds(1));
        clock.MoveWallClock(TimeSpan.FromSeconds(9));

        var diagnostics = monitor.Observe(clock.Capture());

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
        var clock = new FakeHostClock(initialMonotonicTicks: 100);
        var monitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        monitor.Observe(clock.Capture());
        clock.MoveWallClock(TimeSpan.FromSeconds(1));
        clock.MoveMonotonicTicks(-1);

        var diagnostics = monitor.Observe(clock.Capture());

        Assert.Multiple(() =>
        {
            Assert.That(diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
            Assert.That(monitor.TimeContinuityLost, Is.True);
        });
    }

    [Test]
    public void DelayedEarlierCaptureDoesNotReportRegression()
    {
        var clock = new FakeHostClock();
        var monitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        var first = clock.Capture();
        clock.Advance(TimeSpan.FromSeconds(1));
        var delayedSecond = clock.Capture();
        clock.Advance(TimeSpan.FromSeconds(1));
        var third = clock.Capture();
        clock.Advance(TimeSpan.FromSeconds(1));
        var fourth = clock.Capture();

        monitor.Observe(first);
        monitor.Observe(third);
        var delayedDiagnostics = monitor.Observe(delayedSecond);
        var nextDiagnostics = monitor.Observe(fourth);

        Assert.Multiple(() =>
        {
            Assert.That(delayedDiagnostics, Is.Empty);
            Assert.That(nextDiagnostics.Select(item => item.Code),
                Does.Not.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
            Assert.That(monitor.TimeContinuityLost, Is.False);
        });
    }

    [Test]
    public void OutOfOrderObservationCannotHideMonotonicClockRegression()
    {
        var clock = new FakeHostClock();
        var monitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        var first = clock.Capture();
        clock.Advance(TimeSpan.FromTicks(100));
        var delayedSecond = clock.Capture();
        clock.MoveMonotonicTicks(-50);
        var third = clock.Capture();

        monitor.Observe(first);
        var thirdDiagnostics = monitor.Observe(third);
        var delayedDiagnostics = monitor.Observe(delayedSecond);

        Assert.Multiple(() =>
        {
            Assert.That(
                thirdDiagnostics.Concat(delayedDiagnostics).Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
            Assert.That(monitor.TimeContinuityLost, Is.True);
        });
    }

    [Test]
    public void OutOfOrderObservationCannotHideWallClockRegression()
    {
        var clock = new FakeHostClock();
        var monitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        var first = clock.Capture();
        clock.Advance(TimeSpan.FromSeconds(10));
        var delayedSecond = clock.Capture();
        clock.MoveWallClock(TimeSpan.FromSeconds(-8));
        var third = clock.Capture();

        monitor.Observe(first);
        var thirdDiagnostics = monitor.Observe(third);
        var delayedDiagnostics = monitor.Observe(delayedSecond);
        var diagnosticCodes = thirdDiagnostics
            .Concat(delayedDiagnostics)
            .Select(item => item.Code)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(diagnosticCodes,
                Does.Contain(CanSessionDiagnosticCode.WallClockMovedBackward));
            Assert.That(diagnosticCodes,
                Does.Contain(CanSessionDiagnosticCode.WallClockJumped));
        });
    }
}
