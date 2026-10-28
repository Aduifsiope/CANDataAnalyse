using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolLocalPerformanceTests
{
    [TestCase(64)]
    [TestCase(512)]
    [Explicit]
    [Category("M24Local")]
    public void ManyRulesAndConditionsPreserveEveryIndependentSignalEvidence(int ruleCount) => OnDispatcher(async () =>
    {
        const int cycles = 100;
        var root = NewPhase14Directory("rules-" + ruleCount); var input = await CreateManyRulesAsync(root, ruleCount, cycles);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            Assert.That(window.Workspace.Validate(), Is.Empty);
            Assert.That(input.Definition.Rules.Sum(r => r.Preconditions.Count + 2), Is.EqualTo(ruleCount * 8));
            Assert.That(input.Definition.Rules.SelectMany(r => new[] { r.Trigger, r.Target }.Concat(r.Preconditions)).Select(c => c.Signal).Distinct().Count(), Is.EqualTo(ruleCount * 2));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await probe.StartAsync(input.Dbc, input.Log);
            var runClock = Stopwatch.StartNew(); var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            probe.Measure("RunAndAutomaticLoadingMilliseconds", runClock.Elapsed.TotalMilliseconds);
            probe.Measure("EnabledRules", ruleCount); probe.Measure("ConditionReferences", ruleCount * 8);
            probe.Measure("DistinctSignals", ruleCount * 2); probe.Measure("InputFrames", cycles * 200);
            Assert.That(saved.IsFinalized, Is.True); Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.InputIssues, Is.Empty); Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(ruleCount * cycles)); Assert.That(saved.RetainedAuditCount, Is.Zero);
            Assert.That(saved.Summary.Rules.Count, Is.EqualTo(ruleCount));
            foreach (var summary in saved.Summary.Rules)
            {
                Assert.That(summary.TriggerCount, Is.EqualTo(cycles)); Assert.That(summary.Passed, Is.EqualTo(cycles / 2));
                Assert.That(summary.Violations, Is.EqualTo(cycles / 2)); Assert.That(summary.Indeterminate, Is.Zero);
                Assert.That(summary.NotApplicable, Is.Zero); Assert.That(summary.State, Is.EqualTo(ProtocolRuleState.Completed));
            }
            var verification = Stopwatch.StartNew(); long verified = 0;
            while (verified < ruleCount * cycles)
            {
                var page = await window.Workspace.Results!.ReadAssertionsPageAsync(verified, 100);
                Assert.That(page.TotalCount, Is.EqualTo(ruleCount * cycles)); Assert.That(page.Entries, Is.Not.Empty);
                foreach (var row in page.Entries)
                {
                    var cycle = (int)(verified / ruleCount); var rule = (int)(verified % ruleCount);
                    AssertScaleEvidence(row, input.Definition, rule, cycle); verified++;
                }
            }
            probe.Measure("FullEvidenceVerificationMilliseconds", verification.Elapsed.TotalMilliseconds);
            var selected = await window.Workspace.Results!.ReadAssertionsPageAsync(45, 5, input.Definition.Rules[^1].Id, verdict: ProtocolAssertionVerdict.Pass);
            Assert.That(selected.TotalCount, Is.EqualTo(50));
            for (var i = 0; i < selected.Entries.Count; i++) AssertScaleEvidence(selected.Entries[i], input.Definition, ruleCount - 1, 90 + i * 2);
            Assert.That(selected.Entries.Count, Is.EqualTo(5));
            await probe.FinishAsync(root, saved);
            Assert.That(probe.MaximumUiDelayMilliseconds, Is.LessThan(1000));
            Assert.That(probe.PeakWorkingSetBytes - probe.BaselineWorkingSetBytes, Is.LessThan(512L * 1024 * 1024));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    [Explicit]
    [Category("M24Local")]
    public void ManualLargeResultLoadingCanStopOrCloseWithoutChangingTheSavedRun(bool close) => OnDispatcher(async () =>
    {
        var root = NewPhase14Directory(close ? "manual-close" : "manual-stop"); var input = await CreateSyntheticAsync(root, 20_000);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            var original = window.Workspace.Results; var rows = window.DisplayedAssertions;
            await probe.StartAsync(input.Dbc, input.Log);
            var opening = window.OpenResultsAsync(saved.DirectoryPath);
            await Task.Delay(50);
            Assert.That(window.Workspace.IsLoadingResults, Is.True, "Exercise an in-progress large read, not the completed state.");
            Assert.That(window.Workspace.IsRunning, Is.False);
            var stop = (Button)window.FindName("StopCaseButton");
            Assert.That(stop.IsEnabled, Is.True); Assert.That(stop.Content, Is.EqualTo(ProtocolTestUi.Text("Test.CancelResultLoading")));
            Assert.That(((Button)window.FindName("RunCaseButton")).IsEnabled, Is.False);
            Assert.That(((Button)window.FindName("OpenResultButton")).IsEnabled, Is.False);
            var stopping = Stopwatch.StartNew();
            if (close) Assert.That(await window.RequestCloseAsync(), Is.True);
            else stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await opening; var latency = stopping.Elapsed.TotalMilliseconds;
            probe.Measure(close ? "CloseDuringManualLoadingMilliseconds" : "StopManualLoadingMilliseconds", latency);
            Assert.That(window.Workspace.IsLoadingResults, Is.False); Assert.That(window.Workspace.IsRunning, Is.False);
            Assert.That(window.Workspace.LastRun, Is.SameAs(saved));
            if (!close)
            {
                Assert.That(window.Workspace.Results, Is.SameAs(original)); Assert.That(window.DisplayedAssertions, Is.SameAs(rows));
                Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Is.EqualTo(ProtocolTestUi.Text("Test.ManualResultLoadingCanceled")));
                window.Width = 980; window.Height = 650;
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.That(((DataGrid)window.FindName("InstanceGrid")).ActualHeight, Is.GreaterThanOrEqualTo(100), "The one-row summary must leave room for visible instances at minimum window size.");
                ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(root, "manual-canceled-zh.png"));
                LocalizationRuntime.ChangeLanguage(AppLanguage.English);
                Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Is.EqualTo("Loading canceled; previous results unchanged."));
                Assert.That(((TextBlock)window.FindName("PageText")).Text, Is.EqualTo(ProtocolTestUi.Format("Test.PageRange", 1, 100, 20_000)));
                ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(root, "manual-canceled-en.png"));
                await window.OpenResultsAsync(saved.DirectoryPath);
                Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Is.EqualTo("Results loaded."));
                Assert.That(window.Workspace.Results, Is.Not.SameAs(original)); Assert.That(window.DisplayedAssertions.Count, Is.EqualTo(100));
            }
            else
            {
                Assert.That(window.IsClosed, Is.True);
                foreach (var path in Directory.EnumerateFiles(saved.DirectoryPath))
                { using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            }
            await using var reader = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
            Assert.That(reader.Summary!.RunId, Is.EqualTo(saved.Summary.RunId));
            Assert.That(reader.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed)); Assert.That(reader.AssertionCount, Is.EqualTo(20_000));
            AssertCycle((await reader.ReadAssertionsPageAsync(19_999, 1)).Entries.Single(), 19_999);
            await probe.FinishAsync(root, saved); Assert.That(latency, Is.LessThan(1000));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    private static async Task<(TestCaseDefinition Definition, string Dbc, string Log)> CreateManyRulesAsync(string root, int ruleCount, int cycles)
    {
        var groups = ruleCount / 8; var text = new StringBuilder();
        for (var group = 0; group < groups * 2; group++)
        {
            text.AppendLine($"BO_ {0x100 + group} M{group}: 8 ECU");
            for (var signal = 0; signal < 8; signal++) text.AppendLine($" SG_ S{signal} : {signal * 8}|8@1+ (2,3) [3|513] \"u\" ECU");
        }
        var dbc = Path.Combine(root, "many-rules.dbc"); await File.WriteAllTextAsync(dbc, text.ToString(), new UTF8Encoding(false));
        var log = Path.Combine(root, "many-rules.asc");
        await Task.Run(() =>
        {
            using var writer = new StreamWriter(log, false, new UTF8Encoding(false), 128 * 1024) { NewLine = "\n" };
            writer.WriteLine("base hex timestamps absolute");
            for (var cycle = 0; cycle < cycles; cycle++)
                for (var slot = 0; slot < 200; slot++)
                {
                    var group = slot < groups ? slot + groups : slot < 2 * groups ? slot - groups : slot < 3 * groups ? slot - 2 * groups : -1;
                    var value = slot < groups ? cycle % 2 == 0 ? "01" : "00" : slot >= 2 * groups && slot < 3 * groups ? "01" : "00";
                    var id = group < 0 ? 0x700 : 0x100 + group;
                    writer.WriteLine($"{((cycle * 200L + slot) / 10_000m).ToString("0.0000", CultureInfo.InvariantCulture)} 1 {id:X} Rx d 8 {string.Join(' ', Enumerable.Repeat(value, 8))}");
                }
        });
        TestSignalReference Signal(int rule, bool target)
        { var group = rule / 8 + (target ? groups : 0); return new((uint)(0x100 + group), CanFrameFormat.Standard, null, "M" + group, "S" + rule % 8, "u"); }
        var rules = Enumerable.Range(0, ruleCount).Select(rule => new TestRuleDefinition
        {
            Name = "Independent rule " + rule,
            Trigger = new() { Signal = Signal(rule, false), Value = TestOperand.Numeric(5) },
            Target = new() { Signal = Signal(rule, true), Value = TestOperand.Numeric(5) },
            Preconditions = Enumerable.Range(1, 6).Select(offset => new TestSignalCondition
            { Signal = Signal((rule + offset) % ruleCount, true), Comparison = TestComparison.GreaterOrEqual, Value = TestOperand.Numeric(3) }).ToArray()
        }).ToArray();
        return (new() { Name = "Independent multi-rule scaling", Dbc = new("many-rules.dbc", await HashAsync(dbc)), Rules = rules }, dbc, log);
    }

    private static void AssertScaleEvidence(ProtocolAssertionResult row, TestCaseDefinition definition, int rule, int cycle)
    {
        var groups = definition.Rules.Count / 8; var slot = 2 * groups + rule / 8;
        var now = (cycle * 200 + slot) / 10_000m; var physical = cycle % 2 == 0 ? 5m : 3m;
        Assert.That(row.RuleId, Is.EqualTo(definition.Rules[rule].Id)); Assert.That(row.InstanceNumber, Is.EqualTo(cycle + 1));
        Assert.That(row.TriggerSeconds, Is.EqualTo(now)); Assert.That(row.TriggerSource.FirstLine, Is.EqualTo(cycle * 200 + slot + 2));
        Assert.That(row.Verdict, Is.EqualTo(cycle % 2 == 0 ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
        var evidence = new[] { row.Target }.Concat(row.Preconditions).ToArray();
        var conditions = new[] { definition.Rules[rule].Target }.Concat(definition.Rules[rule].Preconditions).ToArray();
        Assert.That(evidence.Length, Is.EqualTo(7));
        for (var i = 0; i < evidence.Length; i++)
        {
            var sample = evidence[i]!; var targetSlot = (int)conditions[i].Signal!.MessageId - 0x100 - groups;
            Assert.That(sample.Signal, Is.EqualTo(conditions[i].Signal)); Assert.That(sample.NumericValue, Is.EqualTo(physical));
            Assert.That(sample.InvalidReason, Is.Null); Assert.That(sample.Source.FirstLine, Is.EqualTo(cycle * 200 + targetSlot + 2));
            Assert.That(sample.SampleSeconds, Is.EqualTo((cycle * 200 + targetSlot) / 10_000m));
            Assert.That(sample.AgeMilliseconds, Is.EqualTo((slot - targetSlot) / 10m));
        }
    }

    private static string NewPhase14Directory(string name)
    {
        var root = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-14", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); TestContext.Progress.WriteLine("M24 phase 14 artifacts: " + root); return root;
    }
}
