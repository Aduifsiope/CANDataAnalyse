using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Charting;

public sealed class OnlineSignalSampleDecoderTests
{
    [Test]
    public void EmitsMultiplexedSamplesOnlyWhenTheirBranchIsActive()
    {
        var mux = new CanSignalDefinition(
            "FrameSequence", 0, 8, SignalByteOrder.Intel, false, 1, 0,
            0, 255, "", [], [], Multiplexing: CanSignalMultiplexing.Multiplexer());
        var header = new CanSignalDefinition(
            "HeaderValue", 8, 8, SignalByteOrder.Intel, false, 1, 0,
            0, 255, "", [], [], Multiplexing: CanSignalMultiplexing.Multiplexed(
                "FrameSequence", [new(0, 0)]));
        var voltage = new CanSignalDefinition(
            "CellVoltage", 8, 16, SignalByteOrder.Intel, false, 1, 0,
            0, 65535, "mV", [], [], Multiplexing: CanSignalMultiplexing.Multiplexed(
                "FrameSequence", [new(1, 255)]));
        var message = new CanMessageDefinition(
            0x100, CanFrameFormat.Standard, "CellUpload", 8, "ECU", [mux, header, voltage]);
        var selections = new[]
        {
            new SelectedSignal(0x100, CanFrameFormat.Standard, "CellUpload", "HeaderValue", "", "#1", true),
            new SelectedSignal(0x100, CanFrameFormat.Standard, "CellUpload", "CellVoltage", "mV", "#2", true),
        };
        var decoder = new OnlineSignalSampleDecoder(new CanDatabase([message]), selections);
        var samples = new List<OnlineSignalSample>();

        decoder.Decode(CanFrame.CreateDataFrame(0, 0x100, CanFrameFormat.Standard, [0, 42, 0]),
            1, 0, samples.Add);
        decoder.Decode(CanFrame.CreateDataFrame(1, 0x100, CanFrameFormat.Standard, [1, 0x68, 0x10]),
            2, 1, samples.Add);

        Assert.Multiple(() =>
        {
            Assert.That(samples.Select(sample => sample.Signal.SignalName),
                Is.EqualTo(new[] { "HeaderValue", "CellVoltage" }));
            Assert.That(samples.Select(sample => sample.Value), Is.EqualTo(new[] { 42d, 4200d }));
        });
    }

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
