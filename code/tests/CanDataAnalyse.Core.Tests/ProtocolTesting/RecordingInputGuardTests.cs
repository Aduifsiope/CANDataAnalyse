using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class RecordingInputGuardTests
{
    [TestCase("capture.part0001.asc", false)]
    [TestCase("capture.standard.asc", false)]
    [TestCase("capture.asc", true)]
    public async Task MissingSidecarCannotBypassTheRecordingAdapter(string name, bool privateHeader)
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var dbc = Path.Combine(directory, "boundary.dbc");
            await File.WriteAllTextAsync(dbc, """
                BO_ 256 Condition: 8 ECU
                 SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 257 Target: 8 ECU
                 SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
                """);
            var path = Path.Combine(directory, name);
            await File.WriteAllTextAsync(path, (privateHeader ? "// CANDataAnalyse:1 header {}\n" : "") +
                "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" +
                "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01");
            var definition = new TestCaseDefinition
            {
                Name = "Recording bypass guard",
                Dbc = new("boundary.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
                Rules = [new()
                {
                    Name = "Synthetic guard",
                    Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
                }]
            };
            var results = 0;
            var summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(path),
                (_, _) => { results++; return ValueTask.CompletedTask; });
            Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
            Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RECORDING_SET_ADAPTER_REQUIRED"));
            Assert.That(results, Is.Zero);
        }
        finally { Directory.Delete(directory, true); }
    }
}
