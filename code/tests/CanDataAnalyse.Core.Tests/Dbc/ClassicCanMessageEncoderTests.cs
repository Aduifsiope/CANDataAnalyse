using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class ClassicCanMessageEncoderTests
{
    [Test]
    public void EncodesOnlyTheSelectedSingleLevelMultiplexBranch()
    {
        var mux = Signal("FrameSequence", 0, 8, SignalByteOrder.Intel, false, 1, 0) with
        {
            Multiplexing = CanSignalMultiplexing.Multiplexer(),
        };
        var header = Signal("HeaderValue", 8, 8, SignalByteOrder.Intel, false, 1, 0) with
        {
            Multiplexing = CanSignalMultiplexing.Multiplexed("FrameSequence", [new(0, 0)]),
        };
        var voltage = Signal("CellVoltage", 8, 16, SignalByteOrder.Intel, false, 1, 0) with
        {
            Multiplexing = CanSignalMultiplexing.Multiplexed("FrameSequence", [new(1, 255)]),
        };
        var message = Message(0x100, 3, mux, header, voltage);
        var encoder = new ClassicCanMessageEncoder();

        var headerResult = encoder.Encode(message, new Dictionary<string, double>
        {
            ["FrameSequence"] = 0,
            ["HeaderValue"] = 42,
            ["CellVoltage"] = 999,
        });
        var voltageResult = encoder.Encode(message, new Dictionary<string, double>
        {
            ["FrameSequence"] = 2,
            ["HeaderValue"] = 99,
            ["CellVoltage"] = 4200,
        });

        Assert.Multiple(() =>
        {
            Assert.That(headerResult.Succeeded, Is.True, headerResult.Error);
            Assert.That(headerResult.Data, Is.EqualTo(new byte[] { 0, 42, 0 }));
            Assert.That(voltageResult.Succeeded, Is.True, voltageResult.Error);
            Assert.That(voltageResult.Data, Is.EqualTo(new byte[] { 2, 0x68, 0x10 }));
        });
    }

    [TestCase(32, 1.52587890625e-12, 1000000000d, 1000000000.0000001, 65536L)]
    [TestCase(64, 0.1, 0d, 900719925474090.4, 9007199254740904L)]
    public void ExactScalingWinsEvenWhenBinaryInverseAppearsIntegral(int bits, double factor, double offset,
        double physical, long expected)
    {
        foreach (var order in new[] { SignalByteOrder.Intel, SignalByteOrder.Motorola })
        {
            var signal = Signal("Value", order == SignalByteOrder.Intel ? 0 : 7, bits, order, false, factor, offset);
            var result = new ClassicCanMessageEncoder().Encode(Message(0x123, bits / 8, signal),
                new Dictionary<string, double> { [signal.Name] = physical });
            Assert.That(result.Succeeded, Is.True, result.Error);
            var bytes = Enumerable.Range(0, bits / 8).Select(i => (byte)(expected >> (8 * i)));
            Assert.That(result.Data, Is.EqualTo(order == SignalByteOrder.Intel ? bytes : bytes.Reverse()));
        }
    }
    [Test]
    public void SmallScaleAndLargeOffsetRecoverDecimalRawInsteadOfRoundedBinaryGuess()
    {
        var signal = Signal("Value", 0, 32, SignalByteOrder.Intel, false, 1e-8, 1e9);
        var result = new ClassicCanMessageEncoder().Encode(Message(0x123, 4, signal),
            new Dictionary<string, double> { [signal.Name] = 1000000000.0000001 });
        Assert.That(result.Succeeded, Is.True, result.Error);
        Assert.That(result.Data, Is.EqualTo(new byte[] { 10, 0, 0, 0 }));
    }
    [Test]
    public void DecimalScaleAcceptsLargeRepresentablePhysicalValue()
    {
        var signal = Signal("Value", 0, 32, SignalByteOrder.Intel, false, 0.1, 0);
        var result = new ClassicCanMessageEncoder().Encode(Message(0x123, 4, signal),
            new Dictionary<string, double> { [signal.Name] = 100000000.1 });
        Assert.That(result.Succeeded, Is.True, result.Error);
        Assert.That(result.Data, Is.EqualTo(new byte[] { 0x01, 0xCA, 0x9A, 0x3B }));
    }
    [TestCase(64, true)]
    [TestCase(64, false)]
    [TestCase(63, false)]
    public void RejectsExclusiveUpperBoundAndAcceptsItsPredecessor(int length, bool signed)
    {
        foreach (var order in new[] { SignalByteOrder.Intel, SignalByteOrder.Motorola })
        foreach (var factor in new[] { 1d, 0.5d })
        {
            var signal = Signal("Value", order == SignalByteOrder.Intel ? 0 : 7, length, order, signed, factor, 0);
            var encoder = new ClassicCanMessageEncoder();
            var limit = Math.ScaleB(1d, signed ? length - 1 : length);
            CanMessageEncodeResult Encode(double raw) => encoder.Encode(Message(0x123, 8, signal),
                new Dictionary<string, double> { [signal.Name] = raw * factor });
            Assert.That(Encode(limit).Succeeded, Is.False);
            Assert.That(Encode(Math.BitDecrement(limit)).Succeeded, Is.True);
            Assert.That(Encode(signed ? -limit : 0).Succeeded, Is.True);
            Assert.That(Encode(signed ? Math.BitDecrement(-limit) : -1).Succeeded, Is.False);
        }
    }

    [TestCase(SignalByteOrder.Intel)]
    [TestCase(SignalByteOrder.Motorola)]
    public void RejectsLargeFractionalRawValues(SignalByteOrder order)
    {
        var signal = Signal("Value", order == SignalByteOrder.Intel ? 0 : 7, 32, order, false, 0.5, 3);
        var result = new ClassicCanMessageEncoder().Encode(Message(0x123, 8, signal),
            new Dictionary<string, double> { [signal.Name] = 1000000000.4 * 0.5 + 3 });
        Assert.That(result.Succeeded, Is.False);
    }

    [Test]
    public void EncodesIntelAndMotorolaPhysicalValuesAndRoundTripsThroughDecoder()
    {
        var intel = Signal("Intel", 0, 12, SignalByteOrder.Intel, false, 0.5, -10);
        var motorola = Signal("Motorola", 23, 8, SignalByteOrder.Motorola, true, 2, 0);
        var message = Message(0x123, 4, intel, motorola);
        var encoder = new ClassicCanMessageEncoder();

        var result = encoder.Encode(message, new Dictionary<string, double>
        {
            [intel.Name] = 502,
            [motorola.Name] = -20,
        });

        Assert.That(result.Succeeded, Is.True, result.Error);
        var frame = CanFrame.CreateClassicDataFrame(
            0,
            message.Id,
            message.Format,
            result.Data);
        var decoder = new CanSignalDecoder();
        Assert.Multiple(() =>
        {
            Assert.That(decoder.Decode(frame, intel).PhysicalValue, Is.EqualTo(502));
            Assert.That(decoder.Decode(frame, motorola).PhysicalValue, Is.EqualTo(-20));
        });
    }

    [Test]
    public void RejectsValueThatCannotBeRepresentedWithoutSilentRounding()
    {
        var signal = Signal("Scaled", 0, 8, SignalByteOrder.Intel, false, 0.5, 0);
        var result = new ClassicCanMessageEncoder().Encode(
            Message(0x123, 1, signal),
            new Dictionary<string, double> { [signal.Name] = 1.1 });

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain("representable"));
        });
    }

    [Test]
    public void RejectsOverlappingSignalsAndCanFdMessages()
    {
        var first = Signal("First", 0, 8, SignalByteOrder.Intel, false, 1, 0);
        var second = Signal("Second", 4, 8, SignalByteOrder.Intel, false, 1, 0);
        var encoder = new ClassicCanMessageEncoder();

        var overlap = encoder.Encode(
            Message(0x123, 2, first, second),
            new Dictionary<string, double>());
        var fd = encoder.Encode(
            new CanMessageDefinition(
                0x123,
                CanFrameFormat.Standard,
                "FD",
                12,
                "Node",
                Array.Empty<CanSignalDefinition>(),
                new CanMessageProtocolRule(
                    CanProtocolType.CanFd,
                    CanMessageProtocolRuleSource.VFrameFormatAssignment)),
            new Dictionary<string, double>());

        Assert.Multiple(() =>
        {
            Assert.That(overlap.Succeeded, Is.False);
            Assert.That(overlap.Error, Does.Contain("overlap"));
            Assert.That(fd.Succeeded, Is.False);
            Assert.That(fd.Error, Does.Contain("Classic CAN"));
        });
    }

    private static CanSignalDefinition Signal(
        string name,
        int startBit,
        int length,
        SignalByteOrder byteOrder,
        bool signed,
        double factor,
        double offset) =>
        new(
            name,
            startBit,
            length,
            byteOrder,
            signed,
            factor,
            offset,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

    private static CanMessageDefinition Message(
        uint id,
        int dlc,
        params CanSignalDefinition[] signals) =>
        new(id, CanFrameFormat.Standard, "Message", dlc, "Node", signals);
}
