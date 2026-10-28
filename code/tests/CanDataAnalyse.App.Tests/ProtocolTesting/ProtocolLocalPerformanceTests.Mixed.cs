using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolLocalPerformanceTests
{
    [Test]
    [Explicit]
    [Category("M24Local")]
    public void MaximumMixedRuleConfigurationPreservesAllModesAndTheirSeparateEvidence() => OnDispatcher(async () =>
    {
        const int groups = 128, cycles = 100, framesPerCycle = groups * 4;
        var root = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-15", "mixed-512-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); TestContext.Progress.WriteLine("M24 mixed performance artifacts: " + root);
        var input = await CreateMixedScaleAsync(root, groups, cycles);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            Assert.That(window.Workspace.Validate(), Is.Empty); Assert.That(input.Definition.Rules.Count, Is.EqualTo(512));
            Assert.That(input.Definition.Rules.Sum(r => 2 + r.Preconditions.Count), Is.EqualTo(4096));
            Assert.That(input.Definition.Rules.SelectMany(r => new[] { r.Trigger, r.Target }.Concat(r.Preconditions)).Select(c => c.Signal).Distinct().Count(), Is.EqualTo(1024));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await probe.StartAsync(input.Dbc, input.Log);
            var runClock = Stopwatch.StartNew(); var running = window.RunTestsAsync(Path.Combine(root, "result"));
            var startupFirstYield = runClock.Elapsed.TotalMilliseconds;
            probe.Measure("StartupFirstYieldMilliseconds", startupFirstYield);
            var saved = await running;
            probe.Measure("RunAndAutomaticLoadingMilliseconds", runClock.Elapsed.TotalMilliseconds);
            probe.Measure("InputFrames", framesPerCycle * cycles); probe.Measure("Rules", 512);
            probe.Measure("ConditionReferences", 4096); probe.Measure("DistinctSignals", 1024);
            Assert.That(saved.IsFinalized, Is.True); Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass)); Assert.That(saved.Summary.InputIssues, Is.Empty);
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(512 * cycles)); Assert.That(saved.RetainedAuditCount, Is.Zero);
            Assert.That(saved.Summary.Rules.Count, Is.EqualTo(512));
            foreach (var summary in saved.Summary.Rules)
            {
                Assert.That(summary.State, Is.EqualTo(ProtocolRuleState.Completed)); Assert.That(summary.TriggerCount, Is.EqualTo(cycles));
                Assert.That(summary.CandidateCount, Is.EqualTo(cycles)); Assert.That(summary.Passed, Is.EqualTo(cycles));
                Assert.That(summary.Violations + summary.Indeterminate + summary.NotApplicable + summary.CanceledCount + summary.PendingCount, Is.Zero);
            }
            var identities = input.Definition.Rules.Select((rule, index) => (rule.Id, Group: index / 4, rule.AssertionMode)).ToDictionary(i => i.Id);
            var seen = new HashSet<(Guid, long)>(); long offset = 0; var verification = Stopwatch.StartNew();
            while (offset < 512 * cycles)
            {
                var page = await window.Workspace.Results!.ReadAssertionsPageAsync(offset, 100);
                Assert.That(page.TotalCount, Is.EqualTo(512 * cycles)); Assert.That(page.Entries, Is.Not.Empty);
                foreach (var row in page.Entries)
                {
                    Assert.That(seen.Add((row.RuleId, row.InstanceNumber)), Is.True, "A mode/trigger must not be recorded twice.");
                    var identity = identities[row.RuleId]; Assert.That(row.AssertionMode, Is.EqualTo(identity.AssertionMode));
                    AssertMixedScaleRow(row, identity.Group, checked((int)row.InstanceNumber - 1), groups); offset++;
                }
            }
            Assert.That(seen.Count, Is.EqualTo(512 * cycles)); probe.Measure("EveryStoredEvidenceVerificationMilliseconds", verification.Elapsed.TotalMilliseconds);
            var lastHold = input.Definition.Rules.Last(r => r.AssertionMode == TestAssertionMode.ContinuousHold);
            var filtered = await window.Workspace.Results!.ReadAssertionsPageAsync(95, 5, lastHold.Id);
            Assert.That(filtered.TotalCount, Is.EqualTo(cycles)); Assert.That(filtered.Entries.Count, Is.EqualTo(5));
            for (var i = 0; i < 5; i++) AssertMixedScaleRow(filtered.Entries[i], groups - 1, 95 + i, groups);
            await probe.FinishAsync(root, saved);
            Assert.That(probe.PingCount, Is.GreaterThan(5)); Assert.That(probe.MaximumUiDelayMilliseconds, Is.LessThan(1000));
            Assert.That(startupFirstYield, Is.LessThan(100), "The full mixed workload must retain the startup responsiveness budget.");
            Assert.That(probe.PeakWorkingSetBytes - probe.BaselineWorkingSetBytes, Is.LessThan(512L * 1024 * 1024));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    private static async Task<(TestCaseDefinition Definition, string Dbc, string Log)> CreateMixedScaleAsync(string root, int groups, int cycles)
    {
        var text = new StringBuilder();
        for (var group = 0; group < groups; group++)
        {
            text.AppendLine($"BO_ {0x100 + group} Group{group}: 8 ECU");
            for (var signal = 0; signal < 8; signal++)
                text.AppendLine($" SG_ {MixedSignalName(signal)} : {signal * 8}|8@1+ (2,3) [3|513] \"\" ECU");
        }
        var dbc = Path.Combine(root, "mixed.dbc"); await File.WriteAllTextAsync(dbc, text.ToString(), new UTF8Encoding(false));
        var log = Path.Combine(root, "mixed.asc");
        await Task.Run(() =>
        {
            using var writer = new StreamWriter(log, false, new UTF8Encoding(false), 128 * 1024) { NewLine = "\n" };
            writer.WriteLine("base hex timestamps absolute");
            for (var cycle = 0; cycle < cycles; cycle++)
                for (var stage = 0; stage < 4; stage++)
                    for (var group = 0; group < groups; group++)
                        writer.WriteLine($"{MixedTime(cycle, stage, group).ToString("0.00000", CultureInfo.InvariantCulture)} 1 {0x100 + group:X} Rx d 8 {(stage is 0 or 3 ? "00" : "01")} {group % 8 + 1:X2} 01 02 03 04 05 06");
        });
        TestSignalCondition Condition(int group, int signal) => new()
        {
            Signal = new((uint)(0x100 + group), CanFrameFormat.Standard, null, "Group" + group, MixedSignalName(signal), ""),
            Value = TestOperand.Numeric(signal == 0 ? 5 : signal == 1 ? 5 + 2 * (group % 8) : 3 + 2 * (signal - 1))
        };
        var modes = new[] { TestAssertionMode.ImmediateState, TestAssertionMode.TimedResponse, TestAssertionMode.ContinuousHold, TestAssertionMode.ContinuousConstraint };
        var rules = Enumerable.Range(0, groups).SelectMany(group => modes.Select(mode => new TestRuleDefinition
        {
            Name = "Group " + group + " / " + mode, Trigger = Condition(group, 0), Target = Condition(group, 1),
            Preconditions = Enumerable.Range(2, 6).Select(signal => Condition(group, signal)).ToArray(), AssertionMode = mode,
            ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(20) : null,
            ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
            RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
            ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null
        })).ToArray();
        return (new() { Name = "Independent mixed-mode scale", Dbc = new("mixed.dbc", await HashAsync(dbc)), Rules = rules }, dbc, log);
    }

    private static void AssertMixedScaleRow(ProtocolAssertionResult row, int group, int cycle, int groups)
    {
        Assert.That(cycle, Is.InRange(0, 99)); var trigger = MixedTime(cycle, 1, group);
        var targetStage = row.AssertionMode == TestAssertionMode.ImmediateState ? 1 : 2;
        var observation = row.AssertionMode switch
        {
            TestAssertionMode.ImmediateState => trigger,
            TestAssertionMode.TimedResponse => MixedTime(cycle, 2, group),
            TestAssertionMode.ContinuousHold => trigger + 0.02m,
            _ => MixedTime(cycle, 3, group)
        };
        Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(row.ReasonCode, Is.EqualTo(row.AssertionMode switch
        {
            TestAssertionMode.ImmediateState => "IMMEDIATE_TARGET_MATCHED", TestAssertionMode.TimedResponse => "RESPONSE_EXPECTED_RECEIVED",
            TestAssertionMode.ContinuousHold => "CONTINUOUS_HOLD_COMPLETED", _ => "CONSTRAINT_CONDITION_EXITED"
        }));
        Assert.That(row.TriggerSeconds, Is.EqualTo(trigger)); Assert.That(row.ObservationSeconds, Is.EqualTo(observation));
        Assert.That(row.DeadlineSeconds, Is.EqualTo(row.AssertionMode is TestAssertionMode.TimedResponse or TestAssertionMode.ContinuousHold ? trigger + 0.02m : null));
        Assert.That(row.TriggerSource.FirstLine, Is.EqualTo(MixedLine(cycle, 1, group, groups)));
        var targetValue = 5m + 2 * (group % 8);
        CheckSample(row.Target!, 1, MixedTime(cycle, targetStage, group), observation, MixedLine(cycle, targetStage, group, groups), targetValue);
        Assert.That(row.Preconditions.Count, Is.EqualTo(6));
        for (var i = 0; i < 6; i++) CheckSample(row.Preconditions[i]!, i + 2, trigger, trigger, MixedLine(cycle, 1, group, groups), 5m + 2 * i);
        if (row.AssertionMode == TestAssertionMode.TimedResponse) Assert.That(row.ActualResponseMilliseconds, Is.EqualTo(8m));
        if (row.AssertionMode != TestAssertionMode.ImmediateState)
            CheckSample(row.InitialTarget!, 1, trigger, trigger, MixedLine(cycle, 1, group, groups), targetValue);
        if (row.AssertionMode == TestAssertionMode.ContinuousHold)
            Assert.That(row.CompletionSource!.FirstLine, Is.EqualTo(MixedLine(cycle, 3, 0, groups)));
        if (row.AssertionMode == TestAssertionMode.ContinuousConstraint)
        {
            Assert.That(row.IsObservationLimited, Is.False);
            CheckSample(row.FinalTrigger!, 0, observation, observation, MixedLine(cycle, 3, group, groups), 3m);
            Assert.That(row.CompletionSource!.FirstLine, Is.EqualTo(MixedLine(cycle, 3, group, groups)));
        }
        void CheckSample(ProtocolSampleEvidence sample, int signal, decimal at, decimal evaluatedAt, int line, decimal physical)
        {
            Assert.That(sample.Signal.MessageId, Is.EqualTo(0x100 + group)); Assert.That(sample.Signal.MessageName, Is.EqualTo("Group" + group));
            Assert.That(sample.Signal.SignalName, Is.EqualTo(MixedSignalName(signal))); Assert.That(sample.Source.FirstLine, Is.EqualTo(line));
            Assert.That(sample.SampleSeconds, Is.EqualTo(at)); Assert.That(sample.AgeMilliseconds, Is.EqualTo((evaluatedAt - at) * 1000));
            Assert.That(sample.NumericValue, Is.EqualTo(physical)); Assert.That(sample.EnumRawValue, Is.EqualTo((physical - 3) / 2));
            Assert.That(sample.InvalidReason, Is.Null); Assert.That(sample.DataValidity.Milliseconds, Is.EqualTo(100));
        }
    }
    private static string MixedSignalName(int index) => index == 0 ? "A" : index == 1 ? "B" : "P" + (index - 2);
    private static int MixedLine(int cycle, int stage, int group, int groups) => cycle * groups * 4 + stage * groups + group + 2;
    private static decimal MixedTime(int cycle, int stage, int group) => cycle * 0.05m + (stage switch { 0 => 0m, 1 => 0.002m, 2 => 0.01m, _ => 0.025m }) + group / 100_000m;
}
