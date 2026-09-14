using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Domain;

public sealed class CanFrameTests
{
    [Test]
    public void CreateDataFrameRejectsMoreThanEightBytes()
    {
        var data = Enumerable.Range(0, 9).Select(x => (byte)x).ToArray();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanFrame.CreateDataFrame(0.125, 0x123, CanFrameFormat.Standard, data));
    }

    [Test]
    public void CreateDataFrameCopiesPayload()
    {
        var data = new byte[] { 0x11, 0x22 };

        var frame = CanFrame.CreateDataFrame(0.125, 0x123, CanFrameFormat.Standard, data);
        data[0] = 0xFF;

        Assert.That(frame.TimestampSeconds, Is.EqualTo(0.125));
        Assert.That(frame.Id, Is.EqualTo(0x123));
        Assert.That(frame.Format, Is.EqualTo(CanFrameFormat.Standard));
        Assert.That(frame.Kind, Is.EqualTo(CanFrameKind.Data));
        Assert.That(frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
        Assert.That(frame.Protocol, Is.EqualTo(CanProtocolType.ClassicCan));
        Assert.That(frame.DlcCode, Is.EqualTo(2));
        Assert.That(frame.DataLength, Is.EqualTo(2));
    }

    [Test]
    public void CreateCanFdDataFramePreservesTransportAttributesAndCopiesPayload()
    {
        var data = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();

        var frame = CanFrame.CreateCanFdDataFrame(
            1.25,
            0x18FF50E5,
            CanFrameFormat.Extended,
            15,
            data,
            4,
            CanFrameDirection.Receive,
            bitRateSwitch: true,
            errorStateIndicator: false);
        data[0] = 0xFF;

        Assert.Multiple(() =>
        {
            Assert.That(frame.Protocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(frame.Channel, Is.EqualTo(4));
            Assert.That(frame.Direction, Is.EqualTo(CanFrameDirection.Receive));
            Assert.That(frame.DlcCode, Is.EqualTo(15));
            Assert.That(frame.DataLength, Is.EqualTo(64));
            Assert.That(frame.BitRateSwitch, Is.True);
            Assert.That(frame.ErrorStateIndicator, Is.False);
            Assert.That(frame.Data[0], Is.EqualTo(0));
        });
    }

    [TestCase(0, 0)]
    [TestCase(1, 1)]
    [TestCase(2, 2)]
    [TestCase(3, 3)]
    [TestCase(4, 4)]
    [TestCase(5, 5)]
    [TestCase(6, 6)]
    [TestCase(7, 7)]
    [TestCase(8, 8)]
    [TestCase(9, 12)]
    [TestCase(10, 16)]
    [TestCase(11, 20)]
    [TestCase(12, 24)]
    [TestCase(13, 32)]
    [TestCase(14, 48)]
    [TestCase(15, 64)]
    public void CreateCanFdDataFrameAcceptsEveryStandardDlcMapping(
        int dlcCode,
        int dataLength)
    {
        var frame = CanFrame.CreateCanFdDataFrame(
            0,
            0x123,
            CanFrameFormat.Standard,
            dlcCode,
            new byte[dataLength]);

        Assert.Multiple(() =>
        {
            Assert.That(frame.DlcCode, Is.EqualTo(dlcCode));
            Assert.That(frame.DataLength, Is.EqualTo(dataLength));
        });
    }

    [TestCase(9, 8)]
    [TestCase(15, 48)]
    [TestCase(8, 12)]
    [TestCase(16, 64)]
    public void CreateCanFdDataFrameRejectsDlcAndLengthMismatch(int dlcCode, int length)
    {
        var data = new byte[length];

        Assert.Throws<ArgumentException>(() =>
            CanFrame.CreateCanFdDataFrame(
                0,
                0x123,
                CanFrameFormat.Standard,
                dlcCode,
                data));
    }
}
