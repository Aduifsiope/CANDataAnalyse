using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.Devices.Tests.Capabilities;

public sealed class CanDeviceCapabilitiesTests
{
    private static readonly CanDeviceCapabilities Capabilities = new(
        channelCount: 2,
        protocols: CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd,
        channelModes: new HashSet<CanChannelMode>
        {
            CanChannelMode.Normal,
            CanChannelMode.ListenOnly,
        },
        bitrates: CanBitrateCapabilities.Fixed(
            new[] { 250_000, 500_000 },
            new[] { 1_000_000, 2_000_000 }),
        deviceTimestamp: CreateTimestampCapability());

    private static CanDeviceTimestampCapability CreateTimestampCapability() =>
        CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: true,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DeviceOpen);

    [Test]
    public void AcceptsSupportedCanFdConfiguration()
    {
        var result = Capabilities.Validate(new CanChannelConfiguration(
            1,
            CanProtocolType.CanFd,
            500_000,
            2_000_000,
            CanChannelMode.Normal));

        Assert.That(result.Succeeded, Is.True);
    }

    [Test]
    public void RejectsUnsupportedChannelBeforeAdapterInvocation()
    {
        var result = Capabilities.Validate(new CanChannelConfiguration(
            2,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal));

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelOutOfRange));
        });
    }

    [TestCase(CanProtocolType.ClassicCan, 500000, 1000000)]
    [TestCase(CanProtocolType.CanFd, 500000, null)]
    [TestCase(CanProtocolType.CanFd, 125000, 1000000)]
    public void RejectsUnsupportedBitrateCombination(
        CanProtocolType protocol,
        int arbitrationBitrate,
        int? dataBitrate)
    {
        var result = Capabilities.Validate(new CanChannelConfiguration(
            0,
            protocol,
            arbitrationBitrate,
            dataBitrate,
            CanChannelMode.Normal));

        Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ConfigurationNotSupported));
    }

    [Test]
    public void RangeCapabilityAcceptsValuesInsideBothCanFdRanges()
    {
        var bitrates = CanBitrateCapabilities.Range(
            new CanBitrateRange(125_000, 1_000_000),
            new CanBitrateRange(1_000_000, 8_000_000));

        Assert.Multiple(() =>
        {
            Assert.That(bitrates.Supports(CanProtocolType.CanFd, 500_000, 4_000_000), Is.True);
            Assert.That(bitrates.Supports(CanProtocolType.CanFd, 50_000, 4_000_000), Is.False);
            Assert.That(bitrates.Supports(CanProtocolType.ClassicCan, 500_000, null), Is.True);
        });
    }

    [Test]
    public void RejectsUndefinedAcceptanceFilterMode()
    {
        var result = Capabilities.Validate(new CanChannelConfiguration(
            0,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal,
            new CanAcceptanceFilter(0, uint.MaxValue, (CanAcceptanceFilterMode)99)));

        Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ConfigurationNotSupported));
    }

    [Test]
    public void TimestampCapabilityKeepsExactResolutionAndDisplayPrecision()
    {
        var capability = CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 10_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DevicePowerCycle);

        Assert.Multiple(() =>
        {
            Assert.That(capability.TickDurationNumerator, Is.EqualTo(1));
            Assert.That(capability.TickDurationDenominator, Is.EqualTo(10_000));
            Assert.That(capability.SecondsPerTick, Is.EqualTo(0.0001).Within(1e-12));
            Assert.That(capability.FractionalSecondDigits, Is.EqualTo(4));
        });
    }

    [Test]
    public void TimestampCapabilityRejectsModulusOutsideDeclaredWidth()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanDeviceTimestampCapability.CreateCounter(
                receiveTimestampAvailable: true,
                sendConfirmationTimestampAvailable: false,
                tickDurationNumerator: 1,
                tickDurationDenominator: 1_000,
                counterBitWidth: 8,
                scope: CanDeviceTimestampScope.Channel,
                resetBehavior: CanDeviceTimestampResetBehavior.Unknown,
                counterModulus: 257));
    }
}
