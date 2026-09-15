using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Tests.Frames;

public sealed class CanDeviceFrameValidationTests
{
    [Test]
    public void ClassicRemotePreservesRequestedLengthWithoutPayload()
    {
        var frame = CanDeviceFrame.CreateClassicRemoteFrame(
            0x321,
            CanFrameFormat.Standard,
            requestedDataLength: 8,
            deviceTimestampTicks: 42);

        var core = frame.ToCoreFrame(2.5, 0, CanFrameDirection.Receive);

        Assert.Multiple(() =>
        {
            Assert.That(core.Kind, Is.EqualTo(CanFrameKind.Remote));
            Assert.That(core.Protocol, Is.EqualTo(CanProtocolType.ClassicCan));
            Assert.That(core.DlcCode, Is.EqualTo(8));
            Assert.That(core.Data, Is.Empty);
            Assert.That(frame.DeviceTimestampTicks, Is.EqualTo(42));
        });
    }

    [TestCase(0x800u, CanFrameFormat.Standard)]
    [TestCase(0x20000000u, CanFrameFormat.Extended)]
    public void RejectsIdentifierOutsideFrameFormat(uint id, CanFrameFormat format)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanDeviceFrame.CreateClassicDataFrame(id, format, ReadOnlySpan<byte>.Empty));
    }

    [Test]
    public void RejectsCanFdPayloadThatDoesNotMatchDlc()
    {
        Assert.Throws<ArgumentException>(() =>
            CanDeviceFrame.CreateCanFdDataFrame(
                1,
                CanFrameFormat.Standard,
                dlcCode: 15,
                new byte[63]));
    }

    [TestCase(-1)]
    [TestCase(9)]
    public void RejectsClassicRemoteLengthOutsideRange(int length)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanDeviceFrame.CreateClassicRemoteFrame(1, CanFrameFormat.Standard, length));
    }

    [Test]
    public void ReceiveBatchCopiesFrameCollection()
    {
        var first = CanDeviceFrame.CreateClassicDataFrame(
            1,
            CanFrameFormat.Standard,
            new byte[] { 1 });
        var second = CanDeviceFrame.CreateClassicDataFrame(
            2,
            CanFrameFormat.Standard,
            new byte[] { 2 });
        var source = new[] { first, second };
        var batch = new CanReceiveBatch(
            0,
            1,
            new HostTimeSample(DateTimeOffset.UnixEpoch, 0, 1),
            source);

        source[0] = second;

        Assert.That(batch.Frames.Select(frame => frame.Id), Is.EqualTo(new uint[] { 1, 2 }));
    }
}
