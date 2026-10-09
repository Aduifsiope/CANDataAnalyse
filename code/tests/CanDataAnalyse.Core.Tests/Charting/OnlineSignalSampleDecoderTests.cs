using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Charting;

public sealed class OnlineSignalSampleDecoderTests
{
    [Test]
    public void EmitsOnlyMatchingRealSamplesWithoutRetainingHistory()
    {
        var signal = new CanSignalDefinition(
            "Current", 0, 8, SignalByteOrder.Intel, false, 0.5, 0,
            null, null, "A", Array.Empty<string>(), Array.Empty<CanValueDescription>());
        var message = new CanMessageDefinition(
            0x123, CanFrameFormat.Standard, "Status", 8, "ECU", new[] { signal });
        var selected = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Current", "A", "#123456", true);
        var decoder = new OnlineSignalSampleDecoder(
            new CanDatabase(new[] { message }), new[] { selected });
        var samples = new List<OnlineSignalSample>();

        decoder.Decode(
            CanFrame.CreateDataFrame(double.NaN, 0x123, CanFrameFormat.Standard, new byte[] { 8 }),
            1, null, samples.Add);
        decoder.Decode(
            CanFrame.CreateDataFrame(double.NaN, 0x124, CanFrameFormat.Standard, new byte[] { 8 }),
            2, 0.1, samples.Add);
        decoder.Decode(
            CanFrame.CreateDataFrame(double.NaN, 0x123, CanFrameFormat.Standard, new byte[] { 8 }),
            3, 0.2, samples.Add);
        decoder.Decode(
            CanFrame.CreateDataFrame(double.NaN, 0x123, CanFrameFormat.Standard, new byte[] { 10 }),
            4, 0.2, samples.Add);

        Assert.Multiple(() =>
        {
            Assert.That(samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 3, 4 }));
            Assert.That(samples.Select(sample => sample.TimeSeconds), Is.EqualTo(new[] { 0.2, 0.2 }));
            Assert.That(samples.Select(sample => sample.Value), Is.EqualTo(new[] { 4d, 5d }));
            Assert.That(samples.All(sample => sample.Signal == selected), Is.True);
        });
    }
}
