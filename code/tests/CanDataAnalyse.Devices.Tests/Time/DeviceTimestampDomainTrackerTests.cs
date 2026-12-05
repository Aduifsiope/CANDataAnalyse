using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Time;

[TestFixture]
public sealed class DeviceTimestampDomainTrackerTests
{
    [Test]
    public void DelayedOtherChannelFrameRetainsItsOwnWrapCount()
    {
        var capability = CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 8,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DevicePowerCycle);
        var tracker = new DeviceTimestampDomainTracker("device-1", capability);
        tracker.Resolve(0, CanFrameDirection.Receive, 250, DateTimeOffset.UnixEpoch);
        tracker.Resolve(0, CanFrameDirection.Receive, 2, DateTimeOffset.UnixEpoch);
        var delayed = tracker.Resolve(1, CanFrameDirection.Receive, 254, DateTimeOffset.UnixEpoch);
        Assert.Multiple(() =>
        {
            Assert.That(delayed.WrapCount, Is.Zero);
            Assert.That(delayed.RelativeTimeSeconds, Is.EqualTo(0.004).Within(1e-12));
            Assert.That(tracker.GetSnapshots().Single().WrapCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void ConvertsCanalystResolutionWithoutAccumulatingHostTime()
    {
        var tracker = new DeviceTimestampDomainTracker("device-1", CanalystCapability());

        var first = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_000,
            DateTimeOffset.UnixEpoch);
        var second = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_002,
            DateTimeOffset.UnixEpoch.AddHours(5));

        Assert.Multiple(() =>
        {
            Assert.That(first.RelativeTimeSeconds, Is.Zero);
            Assert.That(second.RelativeTimeSeconds, Is.EqualTo(0.0002).Within(1e-12));
            Assert.That(second.ResolutionSeconds, Is.EqualTo(0.0001).Within(1e-12));
            Assert.That(second.DomainId, Is.EqualTo(first.DomainId));
        });
    }

    [Test]
    public void ExpandsDeclaredCounterWrap()
    {
        var tracker = new DeviceTimestampDomainTracker("device-1", CanalystCapability());

        var first = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            uint.MaxValue - 1UL,
            DateTimeOffset.UnixEpoch);
        var afterWrap = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            1,
            DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(first.RelativeTimeSeconds, Is.Zero);
            Assert.That(first.ZeroRawTimestamp, Is.EqualTo(uint.MaxValue - 1UL));
            Assert.That(first.WrapCount, Is.Zero);
            Assert.That(afterWrap.RelativeTimeSeconds, Is.EqualTo(0.0003).Within(1e-12));
            Assert.That(afterWrap.Epoch, Is.Zero);
            Assert.That(afterWrap.ZeroRawTimestamp, Is.EqualTo(uint.MaxValue - 1UL));
            Assert.That(afterWrap.WrapCount, Is.EqualTo(1));
            Assert.That(tracker.GetSnapshots().Single().ZeroRawTimestamp,
                Is.EqualTo(uint.MaxValue - 1UL));
            Assert.That(tracker.GetSnapshots().Single().WrapCount, Is.EqualTo(1));
            Assert.That(tracker.GetSnapshots().Single().Continuity,
                Is.EqualTo(CanDeviceTimeDomainContinuity.Continuous));
        });
    }

    [Test]
    public void UnexpectedLargeForwardJumpStartsNewEpochInsteadOfProducingNegativeTime()
    {
        var tracker = new DeviceTimestampDomainTracker("device-1", CanalystCapability());
        tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            100,
            DateTimeOffset.UnixEpoch);

        var reset = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            uint.MaxValue - 100UL,
            DateTimeOffset.UnixEpoch.AddSeconds(1));
        var domain = tracker.GetSnapshots().Single();

        Assert.Multiple(() =>
        {
            Assert.That(reset.RelativeTimeSeconds, Is.Zero);
            Assert.That(reset.Epoch, Is.EqualTo(1));
            Assert.That(reset.Diagnostic?.Code,
                Is.EqualTo(CanSessionDiagnosticCode.DeviceTimestampContinuityLost));
            Assert.That(domain.ZeroRawTimestamp, Is.EqualTo(uint.MaxValue - 100UL));
            Assert.That(domain.Continuity,
                Is.EqualTo(CanDeviceTimeDomainContinuity.ContinuityLost));
        });
    }

    [Test]
    public void DelayedFrameAfterWrapIsDiscardedWithoutChangingTheEpoch()
    {
        var capability = CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 8,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DevicePowerCycle);
        var tracker = new DeviceTimestampDomainTracker("device-1", capability);
        tracker.Resolve(0, CanFrameDirection.Receive, 254, DateTimeOffset.UnixEpoch);
        tracker.Resolve(0, CanFrameDirection.Receive, 1, DateTimeOffset.UnixEpoch);
        Assert.That(tracker.GetSnapshots().Single().WrapCount, Is.EqualTo(1));

        var delayed = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            0,
            DateTimeOffset.UnixEpoch.AddSeconds(1));
        var resumed = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            2,
            DateTimeOffset.UnixEpoch.AddSeconds(2));
        var domain = tracker.GetSnapshots().Single();

        Assert.Multiple(() =>
        {
            Assert.That(delayed.DiscardFrame, Is.True);
            Assert.That(delayed.RelativeTimeSeconds, Is.Null);
            Assert.That(resumed.DiscardFrame, Is.False);
            Assert.That(resumed.Epoch, Is.Zero);
            Assert.That(resumed.RelativeTimeSeconds, Is.EqualTo(0.004).Within(1e-12));
            Assert.That(domain.ZeroRawTimestamp, Is.EqualTo(254));
            Assert.That(domain.WrapCount, Is.EqualTo(1));
            Assert.That(domain.Continuity,
                Is.EqualTo(CanDeviceTimeDomainContinuity.Continuous));
        });
    }

    [Test]
    public void ChannelScopedCountersHaveIndependentZeroPoints()
    {
        var capability = CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 16,
            scope: CanDeviceTimestampScope.Channel,
            resetBehavior: CanDeviceTimestampResetBehavior.ChannelStart);
        var tracker = new DeviceTimestampDomainTracker("device-1", capability);

        var can1 = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            100,
            DateTimeOffset.UnixEpoch);
        var can2 = tracker.Resolve(
            1,
            CanFrameDirection.Receive,
            50_000,
            DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(can1.RelativeTimeSeconds, Is.Zero);
            Assert.That(can2.RelativeTimeSeconds, Is.Zero);
            Assert.That(can1.DomainId, Is.Not.EqualTo(can2.DomainId));
        });
    }

    [Test]
    public void MissingExpectedTimestampIsUnavailableAndDiagnosedOnce()
    {
        var tracker = new DeviceTimestampDomainTracker("device-1", CanalystCapability());

        var first = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            null,
            DateTimeOffset.UnixEpoch);
        var repeated = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            null,
            DateTimeOffset.UnixEpoch.AddSeconds(1));
        var transmit = tracker.Resolve(
            0,
            CanFrameDirection.Transmit,
            null,
            DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(first.RelativeTimeSeconds, Is.Null);
            Assert.That(first.Diagnostic?.Code,
                Is.EqualTo(CanSessionDiagnosticCode.DeviceTimestampUnavailable));
            Assert.That(repeated.Diagnostic, Is.Null);
            Assert.That(transmit.RelativeTimeSeconds, Is.Null);
            Assert.That(transmit.Diagnostic, Is.Null);
            Assert.That(tracker.GetSnapshots().Single().ZeroRawTimestamp, Is.Null);
            Assert.That(tracker.GetSnapshots().Single().Continuity,
                Is.EqualTo(CanDeviceTimeDomainContinuity.AwaitingFirstTimestamp));
        });
    }

    [Test]
    public void StartingNewChannelEpochResetsOnlyThatChannelDomain()
    {
        var capability = CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 16,
            scope: CanDeviceTimestampScope.Channel,
            resetBehavior: CanDeviceTimestampResetBehavior.ChannelStart);
        var tracker = new DeviceTimestampDomainTracker("device-1", capability);
        tracker.Resolve(0, CanFrameDirection.Receive, 100, DateTimeOffset.UnixEpoch);
        tracker.Resolve(1, CanFrameDirection.Receive, 200, DateTimeOffset.UnixEpoch);

        tracker.StartNewEpoch(0);
        var restartedCan1 = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            5,
            DateTimeOffset.UnixEpoch);
        var continuingCan2 = tracker.Resolve(
            1,
            CanFrameDirection.Receive,
            205,
            DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(restartedCan1.Epoch, Is.EqualTo(1));
            Assert.That(restartedCan1.RelativeTimeSeconds, Is.Zero);
            Assert.That(continuingCan2.Epoch, Is.Zero);
            Assert.That(continuingCan2.RelativeTimeSeconds, Is.EqualTo(0.005).Within(1e-12));
        });
    }

    [Test]
    public void UnexpectedBackwardCounterIsDiscardedAndTheOriginalTimelineContinues()
    {
        var tracker = new DeviceTimestampDomainTracker("device-1", CanalystCapability());
        tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_000,
            DateTimeOffset.UnixEpoch);
        tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_010,
            DateTimeOffset.UnixEpoch);

        var stale = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            5,
            DateTimeOffset.UnixEpoch.AddSeconds(1));
        var resumed = tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_011,
            DateTimeOffset.UnixEpoch.AddSeconds(2));
        var domain = tracker.GetSnapshots().Single();

        Assert.Multiple(() =>
        {
            Assert.That(stale.DiscardFrame, Is.True);
            Assert.That(stale.RelativeTimeSeconds, Is.Null);
            Assert.That(stale.Diagnostic?.Code,
                Is.EqualTo(CanSessionDiagnosticCode.DeviceTimestampContinuityLost));
            Assert.That(resumed.DiscardFrame, Is.False);
            Assert.That(resumed.Epoch, Is.Zero);
            Assert.That(resumed.RelativeTimeSeconds, Is.EqualTo(0.0011).Within(1e-12));
            Assert.That(domain.Continuity, Is.EqualTo(CanDeviceTimeDomainContinuity.Continuous));
        });
    }

    [Test]
    public void SharedDomainAllowsCrossChannelLateArrivalWithoutStartingNewEpoch()
    {
        var tracker = new DeviceTimestampDomainTracker("device-1", CanalystCapability());
        tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_000,
            DateTimeOffset.UnixEpoch);
        tracker.Resolve(
            0,
            CanFrameDirection.Receive,
            10_010,
            DateTimeOffset.UnixEpoch);

        var lateCan2 = tracker.Resolve(
            1,
            CanFrameDirection.Receive,
            10_005,
            DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(lateCan2.Epoch, Is.Zero);
            Assert.That(lateCan2.RelativeTimeSeconds, Is.EqualTo(0.0005).Within(1e-12));
            Assert.That(lateCan2.Diagnostic, Is.Null);
        });
    }

    private static CanDeviceTimestampCapability CanalystCapability() =>
        CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 10_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DevicePowerCycle);
}
