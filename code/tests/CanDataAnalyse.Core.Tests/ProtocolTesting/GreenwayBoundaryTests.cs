using System.Security.Cryptography;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class GreenwayBoundaryTests
{
    public static IEnumerable<TestCaseData> Cases() => GreenwaySamples.Boundaries().Select(scenario => new TestCaseData(scenario).SetName("Greenway_" + scenario.Code + "_" + scenario.Title));

    [TestCaseSource(nameof(Cases))]
    public async Task IndependentBoundaryMatchesHandwrittenExpectations(object item)
    {
        var scenario = (GreenwayScenario)item;
        Assert.That(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(GreenwaySamples.DbcPath))).ToLowerInvariant(), Is.EqualTo(GreenwaySamples.DbcSha));
        var root = Path.Combine(Path.GetTempPath(), "greenway-boundary-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = await GreenwaySamples.WriteInput(root, scenario);
            var results = new List<ProtocolAssertionResult>(); var audits = new List<ProtocolTriggerAudit>();
            var summary = await new OfflineProtocolTestRunner().RunAsync(scenario.Definition, GreenwaySamples.DbcPath, new(path),
                (row, _) => { results.Add(row); return ValueTask.CompletedTask; },
                triggerAuditConsumer: (row, _) => { audits.Add(row); return ValueTask.CompletedTask; });
            Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed), string.Join(",", summary.InputIssues.Select(issue => issue.Code)));
            Assert.That(summary.InputIssueCount, Is.Zero);
            Assert.That(results.Count, Is.EqualTo(scenario.Expected.Count));
            foreach (var pair in results.Zip(scenario.Expected))
            {
                var actual = pair.First; var expected = pair.Second;
                Assert.That(actual.Verdict, Is.EqualTo(expected.Verdict)); Assert.That(actual.ReasonCode, Is.EqualTo(expected.Reason));
                Assert.That(actual.TriggerSeconds, Is.EqualTo(expected.Trigger)); Assert.That(actual.ObservationSeconds, Is.EqualTo(expected.Observation));
                Assert.That(actual.TriggerSource.FirstLine, Is.EqualTo(Line(expected.TriggerKey)));
                if (expected.TargetKey is { } key) Assert.That(actual.Target!.Source.FirstLine, Is.EqualTo(Line(key)));
                if (expected.Numeric is { } value) Assert.That(actual.Target!.NumericValue, Is.EqualTo(value));
                if (expected.Raw is { } raw) Assert.That(actual.Target!.EnumRawValue, Is.EqualTo(raw));
                if (expected.Age is { } age) Assert.That(actual.Target!.AgeMilliseconds, Is.EqualTo(age));
                if (expected.Confirmation is { } confirmation) Assert.That(actual.HoldConfirmationSeconds, Is.EqualTo(confirmation));
                if (expected.Deadline is { } deadline) Assert.That(actual.DeadlineSeconds, Is.EqualTo(deadline));
                if (expected.PreconditionKeys is { } keys) Assert.That(actual.Preconditions.Select(value => value!.Source.FirstLine), Is.EqualTo(keys.Select(Line)));
                if (expected.PreconditionValues is { } values) Assert.That(actual.Preconditions.Select(value => value!.NumericValue), Is.EqualTo(values.Select(value => (decimal?)value)));
            }
            Assert.That(audits.Count, Is.EqualTo(scenario.Audits.Count));
            foreach (var pair in audits.Zip(scenario.Audits))
            {
                Assert.That(pair.First.Kind, Is.EqualTo(pair.Second.Kind)); Assert.That(pair.First.ReasonCode, Is.EqualTo(pair.Second.Reason));
                Assert.That(pair.First.TriggerSeconds, Is.EqualTo(pair.Second.Trigger)); Assert.That(pair.First.EndSeconds, Is.EqualTo(pair.Second.End));
                Assert.That(pair.First.TriggerSource.FirstLine, Is.EqualTo(Line(pair.Second.TriggerKey)));
            }
            var rule = summary.Rules.Single();
            Assert.That(rule.Passed, Is.EqualTo(results.Count(row => row.Verdict == ProtocolAssertionVerdict.Pass)));
            Assert.That(rule.Violations, Is.EqualTo(results.Count(row => row.Verdict == ProtocolAssertionVerdict.Violation)));
            Assert.That(rule.Indeterminate, Is.EqualTo(results.Count(row => row.Verdict == ProtocolAssertionVerdict.Indeterminate)));
            Assert.That(rule.NotApplicable, Is.EqualTo(results.Count(row => row.Verdict == ProtocolAssertionVerdict.NotApplicable)));
            Assert.That(rule.PendingCount, Is.Zero);
            long Line(string key) => GreenwaySamples.HeaderLines + 1 + scenario.Frames.Select((frame, index) => (frame, index)).Single(row => row.frame.Key == key).index;
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
