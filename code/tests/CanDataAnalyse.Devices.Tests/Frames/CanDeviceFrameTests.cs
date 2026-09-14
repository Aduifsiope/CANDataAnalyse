using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.Tests.Frames;

public sealed class CanDeviceFrameTests
{
    [Test]
    public void CanFdFrameRoundTripsIntoCoreFrameWithoutLosingTransportData()
    {
        var payload = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        var deviceFrame = CanDeviceFrame.CreateCanFdDataFrame(
            0x18FF50E5,
            CanFrameFormat.Extended,
            dlcCode: 15,
            payload,
            bitRateSwitch: true,
            errorStateIndicator: true,
            deviceTimestampTicks: 1234);

        payload[0] = 0xFF;
        var frame = deviceFrame.ToCoreFrame(
            timestampSeconds: 1.25,
            channelIndex: 1,
            CanFrameDirection.Receive);

        Assert.Multiple(() =>
        {
            Assert.That(frame.TimestampSeconds, Is.EqualTo(1.25));
            Assert.That(frame.Id, Is.EqualTo(0x18FF50E5));
            Assert.That(frame.Protocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(frame.Channel, Is.EqualTo(1));
            Assert.That(frame.Direction, Is.EqualTo(CanFrameDirection.Receive));
            Assert.That(frame.DlcCode, Is.EqualTo(15));
            Assert.That(frame.DataLength, Is.EqualTo(64));
            Assert.That(frame.BitRateSwitch, Is.True);
            Assert.That(frame.ErrorStateIndicator, Is.True);
            Assert.That(frame.Data[0], Is.EqualTo(0));
            Assert.That(deviceFrame.DeviceTimestampTicks, Is.EqualTo(1234));
        });
    }
}
