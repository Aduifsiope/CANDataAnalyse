using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class ClassicCanMessageEncoderTests
{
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
