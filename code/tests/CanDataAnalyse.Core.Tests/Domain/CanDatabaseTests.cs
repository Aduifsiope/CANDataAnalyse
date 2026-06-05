using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Domain;

public sealed class CanDatabaseTests
{
    [Test]
    public void DatabaseExposesMessagesAndSignals()
    {
        var signal = new CanSignalDefinition(
            Name: "VehicleSpeed",
            StartBit: 8,
            Length: 16,
            ByteOrder: SignalByteOrder.Intel,
            IsSigned: false,
            Factor: 0.01,
            Offset: 0,
            Minimum: 0,
            Maximum: 250,
            Unit: "km/h",
            Receivers: new[] { "VCU" },
            ValueDescriptions: Array.Empty<CanValueDescription>());

        var message = new CanMessageDefinition(
            Id: 0x123,
            Format: CanFrameFormat.Standard,
            Name: "VehicleStatus",
            Dlc: 8,
            Transmitter: "BMS",
            Signals: new[] { signal });

        var database = new CanDatabase(new[] { message });

        Assert.That(database.Messages, Has.Count.EqualTo(1));
        Assert.That(database.Messages[0].Signals[0].Name, Is.EqualTo("VehicleSpeed"));
    }

    [Test]
    public void DatabaseCopiesMessageCollection()
    {
        var messages = new List<CanMessageDefinition>();

        var database = new CanDatabase(messages);
        messages.Add(new CanMessageDefinition(0x100, CanFrameFormat.Standard, "Message", 8, string.Empty, Array.Empty<CanSignalDefinition>()));

        Assert.That(database.Messages, Is.Empty);
    }
}
