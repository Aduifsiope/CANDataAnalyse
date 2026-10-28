using System.Globalization;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class GreenwayDemoTests
{
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task AllFeatureDemoMatchesIndependentExpectations(bool csv, bool useOverride)
    {
        var demo = GreenwaySamples.Demo(); var root = Path.Combine(Path.GetTempPath(), "greenway-demo-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, csv ? "demo.csv" : "demo.asc");
            await File.WriteAllTextAsync(path, csv ? GreenwaySamples.Csv(demo.Frames) : GreenwaySamples.Asc(demo.Frames));
            var before = TestCaseSerializer.Serialize(demo.Definition); var rows = new List<ProtocolAssertionResult>(); var audits = new List<ProtocolTriggerAudit>();
            var summary = await new OfflineProtocolTestRunner().RunAsync(demo.Definition, GreenwaySamples.DbcPath,
                new(path, CsvTemplate: csv ? GreenwaySamples.Template : null), (row, _) => { rows.Add(row); return ValueTask.CompletedTask; },
                triggerAuditConsumer: (row, _) => { audits.Add(row); return ValueTask.CompletedTask; },
                parameterOverrides: useOverride ? new Dictionary<string, TestOperand> { ["MinimumVoltage"] = TestOperand.Numeric(59.9) } : null);
            Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed), string.Join(",", summary.InputIssues.Select(issue => issue.Code)));
            Assert.That(summary.InputIssueCount, Is.Zero); Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail), "This teaching example intentionally contains violations.");
            Assert.That(summary.Rules.Count, Is.EqualTo(demo.Rules.Count(rule => rule.Enabled)));
            foreach (var rule in demo.Rules)
            {
                var actual = rows.Where(row => row.RuleId == rule.RuleId).OrderBy(row => row.InstanceNumber).ToArray();
                var expected = rule.Expected.Select(row => useOverride && rule.Code == "32" && row.Trigger == 32
                    ? row with { Verdict = ProtocolAssertionVerdict.Pass, Reason = "IMMEDIATE_TARGET_MATCHED" } : row).ToArray();
                Assert.That(actual.Length, Is.EqualTo(expected.Length), rule.Code);
                foreach (var (row, wanted) in actual.Zip(expected))
                {
                    Assert.That(row.Verdict, Is.EqualTo(wanted.Verdict), rule.Code); Assert.That(row.ReasonCode, Is.EqualTo(wanted.Reason), rule.Code);
                    Assert.That(row.TriggerSeconds, Is.EqualTo(wanted.Trigger), rule.Code); Assert.That(row.ObservationSeconds, Is.EqualTo(wanted.Observation), rule.Code);
                    Assert.That(row.TriggerSource.FirstLine, Is.EqualTo(Line(wanted.TriggerKey)), rule.Code);
                    if (wanted.TargetKey is { } key) Assert.That(row.Target!.Source.FirstLine, Is.EqualTo(Line(key)), rule.Code);
                    if (wanted.Numeric is { } value) Assert.That(row.Target!.NumericValue, Is.EqualTo(value), rule.Code);
                    if (wanted.Raw is { } raw) Assert.That(row.Target!.EnumRawValue, Is.EqualTo(raw), rule.Code);
                    if (wanted.Age is { } age) Assert.That(row.Target!.AgeMilliseconds, Is.EqualTo(age), rule.Code);
                    if (wanted.Confirmation is { } confirmation) Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(confirmation), rule.Code);
                    if (wanted.Deadline is { } deadline) Assert.That(row.DeadlineSeconds, Is.EqualTo(deadline), rule.Code);
                    if (wanted.PreconditionKeys is { } keys) Assert.That(row.Preconditions.Select(value => value!.Source.FirstLine), Is.EqualTo(keys.Select(Line)), rule.Code);
                    if (wanted.PreconditionValues is { } values) Assert.That(row.Preconditions.Select(value => value!.NumericValue), Is.EqualTo(values.Select(value => (decimal?)value)), rule.Code);
                }
                var actualAudits = audits.Where(row => row.RuleId == rule.RuleId).ToArray(); Assert.That(actualAudits.Length, Is.EqualTo(rule.Audits.Count), rule.Code);
                foreach (var (row, wanted) in actualAudits.Zip(rule.Audits))
                {
                    Assert.That(row.Kind, Is.EqualTo(wanted.Kind), rule.Code); Assert.That(row.ReasonCode, Is.EqualTo(wanted.Reason), rule.Code);
                    Assert.That(row.TriggerSeconds, Is.EqualTo(wanted.Trigger), rule.Code); Assert.That(row.EndSeconds, Is.EqualTo(wanted.End), rule.Code);
                }
                if (rule.Enabled) Assert.That(summary.Rules.Single(row => row.RuleId == rule.RuleId).PendingCount, Is.Zero);
                else Assert.That(summary.Rules.Any(row => row.RuleId == rule.RuleId), Is.False);
            }
            Assert.That(rows.Count, Is.EqualTo(demo.Rules.Sum(rule => rule.Expected.Count)));
            Assert.That(TestCaseSerializer.Serialize(demo.Definition), Is.EqualTo(before));
            var parameter = summary.Parameters.Single(value => value.Name == "MinimumVoltage");
            Assert.That(parameter.Source, Is.EqualTo(useOverride ? ProtocolRunParameterSource.Override : ProtocolRunParameterSource.Default));
            Assert.That(parameter.Value.Number, Is.EqualTo(useOverride ? 59.9 : 60));
            long Line(string key) => (csv ? 2 : GreenwaySamples.HeaderLines + 1) + demo.Frames.Select((frame, index) => (frame, index)).Single(row => row.frame.Key == key).index;
        }
        finally { Directory.Delete(root, true); }
    }
}

internal static partial class GreenwaySamples
{
    public static CsvTemplate Template => new("Greenway M24 Synthetic CSV", CsvFileEncoding.Utf8, ",", 1,
        new(1, 2, 3, 4, Channel: 5, Direction: 6), CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal,
        CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
    public static string Csv(IReadOnlyList<GreenwayFrame> frames) => "TimeSeconds,CAN_ID,DLC,Data,Channel,Direction\n" +
        string.Join("\n", frames.Select(frame => $"{frame.Time.ToString("0.0000000", CultureInfo.InvariantCulture)},{frame.Id:X},{frame.Data.Length},{frame.Hex},{frame.Channel},{frame.Direction}")) + "\n";
}
