using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestSignalValueDecoderTests
{
    [Test]
    public void DecodesFloatingSignalAsPhysicalValueInsteadOfRawBitPattern()
    {
        var signal = new CanSignalDefinition(
            "FloatingValue", 0, 32, SignalByteOrder.Intel, false, 1, 0,
            null, null, string.Empty, [], [], SignalValueKind.Float32);
        var frame = CanFrame.CreateDataFrame(
            0, 0x123, CanFrameFormat.Standard, BitConverter.GetBytes(1.0f));

        var result = new TestSignalValueDecoder(signal).Decode(frame, null);

        Assert.Multiple(() =>
        {
            Assert.That(result.InvalidReason, Is.Null);
            Assert.That(result.NumericValue, Is.EqualTo(1.0m));
            Assert.That(result.RawValue, Is.EqualTo(1065353216));
        });
    }

    [Test]
    public void ReportsWhetherSingleLevelMultiplexedSignalIsActive()
    {
        var selector = new CanSignalDefinition(
            "FrameSequence", 0, 8, SignalByteOrder.Intel, false, 1, 0,
            0, 255, "", [], [], Multiplexing: CanSignalMultiplexing.Multiplexer());
        var value = new CanSignalDefinition(
            "CellVoltage", 8, 16, SignalByteOrder.Intel, false, 1, 0,
            0, 65535, "mV", [], [], Multiplexing: CanSignalMultiplexing.Multiplexed(
                "FrameSequence", [new(1, 255)]));
        var message = new CanMessageDefinition(
            0x18A812F1, CanFrameFormat.Extended, "CellUpload", 8, "BMS", [selector, value]);
        var decoder = new TestSignalValueDecoder(message, value);

        var header = CanFrame.CreateDataFrame(
            0, message.Id, message.Format, [0, 0x68, 0x10]);
        var cell = CanFrame.CreateDataFrame(
            1, message.Id, message.Format, [1, 0x68, 0x10]);

        Assert.Multiple(() =>
        {
            Assert.That(decoder.IsActive(header), Is.False);
            Assert.That(decoder.IsActive(cell), Is.True);
            Assert.That(decoder.Decode(cell, null).NumericValue, Is.EqualTo(4200m));
        });
    }
}
