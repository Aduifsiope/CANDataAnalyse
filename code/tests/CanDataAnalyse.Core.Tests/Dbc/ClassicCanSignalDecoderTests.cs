using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class ClassicCanSignalDecoderTests
{
    [Test]
    public void DecodeReturnsIeee754PhysicalValueForFloatingSignal()
    {
        var bytes = BitConverter.GetBytes(12.5f);
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, bytes);
        var signal = new CanSignalDefinition(
            "Temperature",
            0,
            32,
            SignalByteOrder.Intel,
            false,
            1,
            0,
            null,
            null,
            "degC",
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>(),
            SignalValueKind.Float32);

        var result = new CanSignalDecoder().Decode(frame, signal);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSupported, Is.True);
            Assert.That(result.PhysicalValue, Is.EqualTo(12.5d).Within(1e-9));
        });
    }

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
    public void DecodePreservesIntelUnsigned64BitValue()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(
            0,
            0x123,
            CanFrameFormat.Standard,
            Enumerable.Repeat((byte)0xFF, 8).ToArray());
        var signal = new CanSignalDefinition(
            "Counter",
            0,
            64,
            SignalByteOrder.Intel,
            false,
            1,
            0,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo((double)ulong.MaxValue));
    }

    [Test]
    public void DecodeRejectsNonFinitePhysicalValue()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(
            0,
            0x123,
            CanFrameFormat.Standard,
            new byte[] { 0x01 });
        var signal = new CanSignalDefinition(
            "InvalidScale",
            0,
            8,
            SignalByteOrder.Intel,
            false,
            double.PositiveInfinity,
            0,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.False);
        Assert.That(result.PhysicalValue, Is.Null);
    }

    [Test]
    public void DecodeReturnsUnsupportedWhenIntelBitRangeOverflowsInt()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(
            0,
            0x123,
            CanFrameFormat.Standard,
            new byte[] { 0x01 });
        var signal = new CanSignalDefinition(
            "HugeStart",
            int.MaxValue,
            8,
            SignalByteOrder.Intel,
            false,
            1,
            0,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.False);
        Assert.That(result.UnsupportedReason, Does.Contain("payload"));
    }

    [Test]
    public void DecodeReturnsPhysicalValueForMotorolaSingleByteSignal()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0xAB });
        var signal = new CanSignalDefinition("MotorolaSignal", 7, 8, SignalByteOrder.Motorola, false, 1, 0, null, null, string.Empty, Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo(0xAB));
    }

    [Test]
    public void DecodeReturnsPhysicalValueForMotorolaCrossByteSignal()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0x0A, 0xB0 });
        var signal = new CanSignalDefinition("MotorolaCrossByte", 3, 8, SignalByteOrder.Motorola, false, 0.5, 1, null, null, string.Empty, Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo(86.5).Within(0.000001));
    }

    [Test]
    public void DecodeReturnsPhysicalValueForMotorolaSignedSignal()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0xFF });
        var signal = new CanSignalDefinition("MotorolaSigned", 7, 8, SignalByteOrder.Motorola, true, 0.5, 0, null, null, string.Empty, Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo(-0.5).Within(0.000001));
    }

    [Test]
    public void DecodeReturnsUnsupportedWhenMotorolaBitPathExceedsPayload()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0x01 });
        var signal = new CanSignalDefinition("MotorolaOverflow", 0, 2, SignalByteOrder.Motorola, false, 1, 0, null, null, string.Empty, Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.False);
        Assert.That(result.UnsupportedReason, Does.Contain("payload"));
    }

    [Test]
    public void DecodeReadsIntelSignalCrossingClassicCanBoundaryInCanFdPayload()
    {
        var decoder = new ClassicCanSignalDecoder();
        var data = new byte[64];
        data[7] = 0xA0;
        data[8] = 0xBC;
        data[9] = 0x0D;
        var frame = CanFrame.CreateCanFdDataFrame(
            0,
            0x123,
            CanFrameFormat.Standard,
            15,
            data);
        var signal = new CanSignalDefinition(
            "CrossBoundary",
            60,
            16,
            SignalByteOrder.Intel,
            false,
            1,
            0,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSupported, Is.True);
            Assert.That(result.RawValue, Is.EqualTo(0xDBCA));
            Assert.That(result.PhysicalValue, Is.EqualTo(0xDBCA));
        });
    }

    [Test]
    public void DecodeReadsMotorolaSignalAtEndOfCanFdPayload()
    {
        var decoder = new ClassicCanSignalDecoder();
        var data = new byte[64];
        data[63] = 0xAB;
        var frame = CanFrame.CreateCanFdDataFrame(
            0,
            0x123,
            CanFrameFormat.Standard,
            15,
            data);
        var signal = new CanSignalDefinition(
            "Tail",
            511,
            8,
            SignalByteOrder.Motorola,
            false,
            1,
            0,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSupported, Is.True);
            Assert.That(result.RawValue, Is.EqualTo(0xAB));
        });
    }
}
