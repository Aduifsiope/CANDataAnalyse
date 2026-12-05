using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class DbcEnumSendEncodingTests
{
    [TestCase("Ready", true)]
    [TestCase(" ready ", true)]
    [TestCase("0.3", false)]
    public void DeviceInputAndEncoderProduceSamePayload(string input, bool named)
    {
        var signal = new CanSignalDefinition("State", 0, 8, SignalByteOrder.Intel, false, 0.1, 0,
            0, 0.3, "", [], [new(3, "Ready")]);
        var message = new CanMessageDefinition(256, CanFrameFormat.Standard, "Status", 1, "BMS", [signal]);
        Assert.That(OnlineCanWorkspaceControl.TryParseSignalValue(signal, input, out var physical, out var raw), Is.True);
        Assert.That(raw.HasValue, Is.EqualTo(named));
        var values = new Dictionary<string, double>();
        var enums = new Dictionary<string, long>();
        if (raw is { } known) enums.Add(signal.Name, known); else values.Add(signal.Name, physical);
        var result = new ClassicCanMessageEncoder().Encode(message, values, enums);
        Assert.That(result.Succeeded, Is.True, result.Error);
        Assert.That(result.Data, Is.EqualTo(new byte[] { 3 }));
    }
}
