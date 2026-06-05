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
    }
}
