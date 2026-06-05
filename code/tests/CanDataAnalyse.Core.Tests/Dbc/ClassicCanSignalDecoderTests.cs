using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class ClassicCanSignalDecoderTests
{
    [Test]
    public void DecodeReturnsPhysicalValueForIntelUnsignedSignal()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0x34, 0x12 });
        var signal = new CanSignalDefinition("Voltage", 0, 16, SignalByteOrder.Intel, false, 0.1, 0, 0, 6553.5, "V", Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo(466.0).Within(0.000001));
    }

    [Test]
    public void DecodeReturnsPhysicalValueForIntelSignedSignal()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0xFF });
        var signal = new CanSignalDefinition("Current", 0, 8, SignalByteOrder.Intel, true, 0.5, 0, null, null, "A", Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo(-0.5).Within(0.000001));
    }

    [Test]
    public void DecodeReturnsUnsupportedForMotorolaSignalInMilestoneTwo()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0x00 });
        var signal = new CanSignalDefinition("MotorolaSignal", 0, 8, SignalByteOrder.Motorola, false, 1, 0, null, null, string.Empty, Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.False);
        Assert.That(result.UnsupportedReason, Is.EqualTo("Motorola signal decoding is not implemented in milestone 2."));
    }
}
