using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed partial class ProtocolLocalPerformanceTests
{
    [TestCase(10_000)]
    [TestCase(100_000)]
    [Explicit]
    [Category("M24Local")]
    public void LargeSyntheticRunKeepsUiResponsiveAndRetainsEveryInstance(int cycles) => OnDispatcher(async () =>
    {
        var root = NewRunDirectory("synthetic-" + cycles);
        var input = await CreateSyntheticAsync(root, cycles);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await probe.StartAsync(input.Dbc, input.Log);
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(saved.IsFinalized, Is.True); Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(cycles));
            Assert.That(saved.Summary.Rules.Single().Passed, Is.EqualTo(cycles / 2));
            Assert.That(saved.Summary.Rules.Single().Violations, Is.EqualTo(cycles / 2));
            Assert.That(saved.Summary.Rules.Single().Indeterminate, Is.Zero);
            Assert.That(window.DisplayedAssertions.Count, Is.EqualTo(100));
            AssertCycle(window.DisplayedAssertions[0], 0); AssertCycle(window.DisplayedAssertions[99], 99);
            var reader = window.Workspace.Results!;
            var pageClock = Stopwatch.StartNew();
            var last = await reader.ReadAssertionsPageAsync(cycles - 100, 100);
            probe.Measure("LastUnfilteredPageMilliseconds", pageClock.Elapsed.TotalMilliseconds);
            Assert.That(last.TotalCount, Is.EqualTo(cycles)); Assert.That(last.Entries.Count, Is.EqualTo(100));
            AssertCycle(last.Entries[0], cycles - 100); AssertCycle(last.Entries[^1], cycles - 1);
            pageClock.Restart();
            var filtered = await reader.ReadAssertionsPageAsync(cycles / 2 - 50, 50, input.Definition.Rules[0].Id, verdict: ProtocolAssertionVerdict.Pass);
            probe.Measure("LastFilteredPageMilliseconds", pageClock.Elapsed.TotalMilliseconds);
            Assert.That(filtered.TotalCount, Is.EqualTo(cycles / 2)); Assert.That(filtered.Entries.Count, Is.EqualTo(50));
            AssertCycle(filtered.Entries[0], cycles - 100); AssertCycle(filtered.Entries[^1], cycles - 2);
            await probe.FinishAsync(root, saved);
            Assert.That(probe.PingCount, Is.GreaterThan(5));
            Assert.That(probe.MaximumUiDelayMilliseconds, Is.LessThan(1000), "Engineering responsiveness budget, not a hardware timing guarantee.");
            Assert.That(probe.PeakWorkingSetBytes - probe.BaselineWorkingSetBytes, Is.LessThan(512L * 1024 * 1024));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(ProtocolRunStage.VerifyingInput)]
    [TestCase(ProtocolRunStage.Replaying)]
    [Explicit]
    [Category("M24Local")]
    public void LargeRunStopsFromTheRealButtonAndCanRunAgain(ProtocolRunStage stage) => OnDispatcher(async () =>
    {
        var root = NewRunDirectory("cancel-" + stage); var input = await CreateSyntheticAsync(root, 100_000);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window); Stopwatch? stopping = null;
        var stop = (Button)window.FindName("StopCaseButton");
        var stopTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(25), DispatcherPriority.Input, (_, _) =>
        {
            var progress = window.Workspace.Progress.Latest;
            if (stopping is null && progress?.Stage == stage && progress.ProcessedRecords >= 10_000 && stop.IsEnabled)
            { stopping = Stopwatch.StartNew(); stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        }, window.Dispatcher);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await probe.StartAsync(input.Dbc, input.Log); stopTimer.Start();
            var saved = await window.RunTestsAsync(Path.Combine(root, "result")); stopTimer.Stop();
            Assert.That(stopping, Is.Not.Null, "Cancellation must occur during the selected stage, not after completion.");
            var latency = stopping!.Elapsed.TotalMilliseconds; probe.Measure("StopToVisibleResultsMilliseconds", latency);
            Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
            Assert.That(saved.IsFinalized, Is.True); Assert.That(window.Workspace.IsRunning, Is.False);
            Assert.That(saved.RetainedAssertionCount, Is.LessThan(100_000));
            Assert.That(window.Workspace.Results!.AssertionCount, Is.EqualTo(saved.RetainedAssertionCount));
            Assert.That(saved.Summary.Rules.Single().Passed, Is.EqualTo((saved.RetainedAssertionCount + 1) / 2));
            Assert.That(saved.Summary.Rules.Single().Violations, Is.EqualTo(saved.RetainedAssertionCount / 2));
            if (stage == ProtocolRunStage.VerifyingInput) Assert.That(saved.RetainedAssertionCount, Is.Zero);
            else
            {
                Assert.That(saved.RetainedAssertionCount, Is.GreaterThan(0));
                var last = await window.Workspace.Results.ReadAssertionsPageAsync(saved.RetainedAssertionCount - 1, 1);
                AssertCycle(last.Entries.Single(), checked((int)saved.RetainedAssertionCount - 1));
            }
            await probe.FinishAsync(root, saved);
            Assert.That(latency, Is.LessThan(1000), "Engineering stop/close budget on the development machine.");
            var retryRoot = Path.Combine(root, "retry"); Directory.CreateDirectory(retryRoot);
            var retry = await CreateSyntheticAsync(retryRoot, 4); window.SetInput(retry.Log);
            var repeated = await window.RunTestsAsync(Path.Combine(root, "retry-result"));
            Assert.That(repeated.Summary.RunId, Is.Not.EqualTo(saved.Summary.RunId));
            Assert.That(repeated.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(window.DisplayedAssertions.Count, Is.EqualTo(4));
            for (var i = 0; i < 4; i++) AssertCycle(window.DisplayedAssertions[i], i);
        }
        finally { stopTimer.Stop(); window.Workspace.Cancel(); await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase("fd")]
    [TestCase("fd-default")]
    [TestCase("classic")]
    [TestCase("csv")]
    [Explicit]
    [Category("M24Local")]
    public void RepositorySamplesUseRealFramesAndKeepTheFormalUiResponsive(string kind) => OnDispatcher(async () =>
    {
        var root = NewRunDirectory("repository-" + kind); var assets = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets");
        var isFd = kind.StartsWith("fd", StringComparison.Ordinal);
        var dbc = isFd ? Path.Combine(assets, "canfd-samples", "CANFD_TEST_DBC.dbc") : Path.Combine(assets, "temp.dbc");
        var log = isFd ? Path.Combine(assets, "canfd-samples", "CANFD_TEST_FILE.asc") : Path.Combine(assets, "temp." + (kind == "csv" ? "csv" : "asc"));
        var expectedHash = (isFd ? "fd" : kind) switch
        {
            "fd" => "619b3a1de6d7dfdca3b2c378b4685d251e0f667434ac8661c7042b298e3e5a43",
            "classic" => "8c9d6fd404cb5b445f6a9e8a8651b054d3c022cb9a63b9b72df91bfc918b16fd",
            _ => "29bc2175737725f8be7c2225f0076b12fbd3d89b484beb529a0f6f65875a1c10"
        };
        Assert.That(await HashAsync(log), Is.EqualTo(expectedHash));
        Assert.That(new FileInfo(log).Length, Is.EqualTo(isFd ? 111_824_903 : kind == "classic" ? 214_868_472 : 4_470_033));
        var hash = await HashAsync(dbc);
        Assert.That(hash, Is.EqualTo(isFd ? "359936c10ee3630b8bf8e434ccbffaa2b772ed5f43806fe8825bec2023611751"
            : "9d360aec0fba09dcdfbb615f57bbf8f6fcfd03374e78a06d49b623c120065da2"));
        var database = new CustomDbcParser().ParseFile(dbc).Database;
        TestRuleDefinition Rule(uint id, string signalName, double minimum)
        {
            var message = database.Messages.Single(m => m.Id == id); var signal = message.Signals.Single(s => s.Name == signalName);
            var condition = new TestSignalCondition { Signal = new(id, message.Format, message.ProtocolRule.RequiredProtocol, message.Name, signal.Name, signal.Unit),
                Comparison = TestComparison.GreaterOrEqual, Value = TestOperand.Numeric(minimum),
                DataValidity = kind == "fd-default" ? new() : new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 86_400_000 } };
            return new() { Name = signalName, InitialCondition = TestInitialConditionHandling.TriggerIfAlreadyTrue, Trigger = condition, Target = condition };
        }
        var rules = isFd ? new[] { Rule(0x5140, "VCDM_VehPitchAg", -180), Rule(0x4140, "VCDM_41_Chks", 0) }
            : kind == "classic" ? [Rule(0x231, "minTemp", -40), Rule(0x241, "Volt", 0)] : [Rule(0x241, "Volt", 0)];
        var definition = new TestCaseDefinition { Name = "Repository performance " + kind, Dbc = new(Path.GetFileName(dbc), hash), Rules = rules };
        var templatePath = kind == "csv" ? Path.Combine(assets, "temp.cantemplate") : null;
        CsvTemplate? template = templatePath is null ? null : new CsvTemplateSerializer().Load(templatePath);
        if (templatePath is not null)
        {
            Assert.That(await HashAsync(templatePath), Is.EqualTo("0a1594c49c3e9f8f1ab84a15b7b8fb074677a5bc42efa569f46542129eabfc8c"));
            File.Copy(templatePath, Path.Combine(root, "template.cantemplate"));
        }
        var sourceLines = await Task.Run(() => File.ReadLines(log).LongCount());
        if (isFd) Assert.That(sourceLines, Is.EqualTo(474_509 + 4));
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window);
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(dbc); window.SetInput(log, template);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await probe.StartAsync(dbc, log, templatePath); probe.Measure("InputPhysicalLines", sourceLines);
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.Verdict, Is.EqualTo(kind == "fd-default" ? ProtocolRunVerdict.Indeterminate : ProtocolRunVerdict.Pass));
            Assert.That(saved.Summary.InputIssueCount, Is.Zero); Assert.That(saved.RetainedAssertionCount, Is.EqualTo(rules.Length));
            var expected = isFd ? new[] { (0.505469m, 5L, 0m), (0.605467m, 7L, 77m) }
                : kind == "classic" ? [(138.9112m, 11L, 27m), (138.9122m, 12L, 61.2m)] : [(46887.906m, 2L, 82.3m)];
            for (var i = 0; i < expected.Length; i++)
            {
                var actual = window.DisplayedAssertions[i];
                Assert.That(actual.TriggerSeconds, Is.EqualTo(expected[i].Item1)); Assert.That(actual.TriggerSource.FirstLine, Is.EqualTo(expected[i].Item2));
                Assert.That(actual.Target!.NumericValue, Is.EqualTo(expected[i].Item3)); Assert.That(actual.Target.Source.FirstLine, Is.EqualTo(expected[i].Item2));
                Assert.That(actual.Target.AgeMilliseconds, Is.Zero);
                Assert.That(actual.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
                Assert.That(actual.Target.DataValidity.Milliseconds, Is.EqualTo(kind == "fd-default" ? 100 : 86_400_000));
            }
            Assert.That(window.Workspace.Progress.Latest!.ProcessedRecords, Is.EqualTo(sourceLines));
            Assert.That(saved.Summary.InputFiles.Single().ContentHash, Is.EqualTo(expectedHash));
            await probe.FinishAsync(root, saved);
            Assert.That(probe.PingCount, Is.GreaterThan(2)); Assert.That(probe.MaximumUiDelayMilliseconds, Is.LessThan(1000));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    private static void AssertCycle(ProtocolAssertionResult result, int cycle)
    {
        Assert.That(result.InstanceNumber, Is.EqualTo(cycle + 1L));
        Assert.That(result.TriggerSeconds, Is.EqualTo(cycle * 0.01m + 0.003m));
        Assert.That(result.TriggerSource.FirstLine, Is.EqualTo(cycle * 10L + 5));
        Assert.That(result.Target!.Source.FirstLine, Is.EqualTo(cycle * 10L + 2));
        Assert.That(result.Target.AgeMilliseconds, Is.EqualTo(3m));
        Assert.That(result.Verdict, Is.EqualTo(cycle % 2 == 0 ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
    }

    [TestCase(false)]
    [TestCase(true)]
    [Explicit]
    [Category("M24Local")]
    public void StopDuringResultLoadingPreservesTheCompletedRunWithoutContinuingToLoadIt(bool waitForLoading) => OnDispatcher(async () =>
    {
        var root = NewRunDirectory("cancel-result-load"); var input = await CreateSyntheticAsync(root, 20_000);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window); Stopwatch? stopping = null;
        var stop = (Button)window.FindName("StopCaseButton");
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) =>
        {
            if (stopping is null && window.Workspace.Progress.Latest?.Stage == ProtocolRunStage.Finished && window.Workspace.IsRunning && stop.IsEnabled &&
                (!waitForLoading || window.Workspace.IsLoadingResults))
            {
                probe.Measure("WasLoadingWhenStopped", window.Workspace.IsLoadingResults ? 1 : 0);
                stopping = Stopwatch.StartNew(); stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }, window.Dispatcher);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await probe.StartAsync(input.Dbc, input.Log); timer.Start();
            var saved = await window.RunTestsAsync(Path.Combine(root, "result")); timer.Stop();
            Assert.That(stopping, Is.Not.Null); var elapsed = stopping!.Elapsed.TotalMilliseconds;
            Assert.That(window.Workspace.Results, Is.Null, "Canceling the load must not finish loading the completed result anyway.");
            Assert.That(window.Workspace.ResultsLoadCanceled, Is.True);
            Assert.That(((TextBlock)window.FindName("ResultSummaryText")).Text, Is.EqualTo(ProtocolTestUi.Text("Test.ResultLoadingCanceled")));
            Assert.That(saved.IsFinalized, Is.True); Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.Rules.Single().Passed, Is.EqualTo(10_000)); Assert.That(saved.Summary.Rules.Single().Violations, Is.EqualTo(10_000));
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(20_000)); Assert.That(window.DisplayedAssertions, Is.Empty);
            Assert.That(window.Workspace.IsRunning, Is.False); probe.Measure("CancelResultLoadMilliseconds", elapsed);
            await probe.FinishAsync(root, saved); Assert.That(elapsed, Is.LessThan(1000));
            await window.Workspace.OpenResultsAsync(saved.DirectoryPath);
            Assert.That(window.Workspace.ResultsLoadCanceled, Is.False);
            var last = await window.Workspace.Results!.ReadAssertionsPageAsync(19_999, 1); AssertCycle(last.Entries.Single(), 19_999);
        }
        finally { timer.Stop(); window.Workspace.Cancel(); await window.DisposeForTestsAsync(); window.Close(); }
    });

    private static async Task<(TestCaseDefinition Definition, string Dbc, string Log)> CreateSyntheticAsync(string root, int cycles)
    {
        var dbc = Path.Combine(root, "synthetic.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """, new UTF8Encoding(false));
        var log = Path.Combine(root, "synthetic.asc");
        await Task.Run(() =>
        {
            using var writer = new StreamWriter(log, false, new UTF8Encoding(false), 128 * 1024) { NewLine = "\n" };
            writer.WriteLine("base hex timestamps absolute");
            for (var cycle = 0; cycle < cycles; cycle++)
                for (var slot = 0; slot < 10; slot++)
                {
                    var id = slot == 0 ? "101" : slot is 1 or 3 ? "100" : "200";
                    var data = slot == 0 ? cycle % 2 == 0 ? "01" : "00" : slot == 3 ? "01" : "00";
                    writer.WriteLine($"{((cycle * 10L + slot) / 1000m).ToString("0.000", CultureInfo.InvariantCulture)} 1 {id} Rx d 1 {data}");
                }
        });
        var hash = await HashAsync(dbc);
        return (new() { Name = "Synthetic throughput - not a boundary substitute", Dbc = new("synthetic.dbc", hash), Rules = [new()
        {
            Name = "Alternating expected target",
            Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
        }] }, dbc, log);
    }

    private static string NewRunDirectory(string name)
    {
        var path = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-13", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path); TestContext.Progress.WriteLine("M24 performance artifacts: " + path); return path;
    }
    private static async Task<string> HashAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }
    private static void OnDispatcher(Func<Task> exercise)
    {
        var original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var task = exercise(); var frame = new DispatcherFrame(); var dispatcher = Dispatcher.CurrentDispatcher;
            _ = Task.WhenAny(task, Task.Delay(TimeSpan.FromMinutes(6))).ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Assert.That(task.IsCompleted, Is.True, "Local performance run exceeded six minutes."); task.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
    }

    private sealed class UiProbe(ProtocolTestWindow window) : IAsyncDisposable
    {
        private readonly CancellationTokenSource cancellation = new();
        private readonly Stopwatch clock = new();
        private readonly Process process = Process.GetCurrentProcess();
        private readonly Dictionary<string, double> measurements = [];
        private readonly List<(string Stage, double AtMilliseconds)> stages = [];
        private readonly Dictionary<string, double> maximumDelayByStage = [];
        private readonly List<UiDelaySample> longestDelays = [];
        private Task sampling = Task.CompletedTask;
        private long allocatedAtStart;
        private TimeSpan cpuAtStart;
        private object[] inputs = [];
        public int PingCount { get; private set; }
        public double MaximumUiDelayMilliseconds { get; private set; }
        public long BaselineWorkingSetBytes { get; private set; }
        public long PeakWorkingSetBytes { get; private set; }
        public async Task StartAsync(string dbc, string log, string? template = null)
        {
            var evidence = new List<object>();
            foreach (var path in template is null ? new[] { dbc, log } : [dbc, log, template])
                evidence.Add(new { Path = path, Bytes = new FileInfo(path).Length, Sha256 = await HashAsync(path) });
            inputs = evidence.ToArray();
            process.Refresh(); BaselineWorkingSetBytes = PeakWorkingSetBytes = process.WorkingSet64;
            cpuAtStart = process.TotalProcessorTime; allocatedAtStart = GC.GetTotalAllocatedBytes(); clock.Start();
            sampling = Task.Run(async () =>
            {
                try
                {
                    while (!cancellation.IsCancellationRequested)
                    {
                        process.Refresh(); PeakWorkingSetBytes = Math.Max(PeakWorkingSetBytes, process.WorkingSet64);
                        var posted = Stopwatch.GetTimestamp(); var postedAt = clock.Elapsed.TotalMilliseconds;
                        var postedStage = CurrentStage();
                        var gen0 = GC.CollectionCount(0); var gen1 = GC.CollectionCount(1); var gen2 = GC.CollectionCount(2);
                        await window.Dispatcher.InvokeAsync(() =>
                        {
                            var delay = Stopwatch.GetElapsedTime(posted).TotalMilliseconds;
                            MaximumUiDelayMilliseconds = Math.Max(MaximumUiDelayMilliseconds, delay); PingCount++;
                            var stage = CurrentStage();
                            maximumDelayByStage[stage] = Math.Max(maximumDelayByStage.GetValueOrDefault(stage), delay);
                            if (longestDelays.Count < 12 || delay > longestDelays[^1].DelayMilliseconds)
                            {
                                longestDelays.Add(new(postedStage, stage, postedAt, delay,
                                    GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2));
                                longestDelays.Sort((left, right) => right.DelayMilliseconds.CompareTo(left.DelayMilliseconds));
                                if (longestDelays.Count > 12) longestDelays.RemoveAt(12);
                            }
                            if (stages.Count == 0 || stages[^1].Stage != stage) stages.Add((stage, clock.Elapsed.TotalMilliseconds));
                        }, DispatcherPriority.Input, cancellation.Token);
                        await Task.Delay(25, cancellation.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            });
        }
        public void Measure(string name, double value) => measurements[name] = value;
        private string CurrentStage() => window.Workspace.IsLoadingResults ? "OpeningResults" :
            !window.Workspace.IsBusy && window.DisplayedAssertions.Count > 0 ? "ResultsVisible" :
            window.Workspace.Progress.Latest?.Stage.ToString() ?? "Starting";
        private sealed record UiDelaySample(string PostedStage, string ExecutedStage, double PostedAtMilliseconds,
            double DelayMilliseconds, int Gen0Collections, int Gen1Collections, int Gen2Collections);
        public async Task FinishAsync(string root, StoredProtocolRun saved)
        {
            cancellation.Cancel(); await sampling; clock.Stop(); process.Refresh();
            var report = new
            {
                SchemaVersion = 1, Environment = new { RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription,
                    ProcessorCount = Environment.ProcessorCount, Environment.Is64BitProcess, ProcessId = Environment.ProcessId },
                Inputs = inputs, ElapsedMilliseconds = clock.Elapsed.TotalMilliseconds,
                CpuMilliseconds = (process.TotalProcessorTime - cpuAtStart).TotalMilliseconds,
                AllocatedBytes = GC.GetTotalAllocatedBytes() - allocatedAtStart, BaselineWorkingSetBytes, PeakWorkingSetBytes,
                ProcessLifetimePeakWorkingSetBytes = process.PeakWorkingSet64, MaximumUiDelayMilliseconds, PingCount,
                Stages = stages.Select(p => new { p.Stage, p.AtMilliseconds }).ToArray(), Measurements = measurements,
                MaximumUiDelayByStageMilliseconds = maximumDelayByStage, LongestUiDelays = longestDelays,
                ResultBytes = Directory.EnumerateFiles(saved.DirectoryPath).Sum(path => new FileInfo(path).Length),
                saved.DirectoryPath, saved.Summary.RunId, saved.Summary.CaseContentHash, saved.Summary.DbcContentHash,
                saved.Summary.LogContentHash, saved.Summary.CsvTemplateSnapshotHash, saved.Summary.InputFiles,
                saved.IsFinalized, saved.Summary.EndReason, saved.Summary.Verdict, saved.RetainedAssertionCount, saved.RetainedAuditCount
            };
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(root, "metrics.json"), json); TestContext.Progress.WriteLine(json);
        }
        public async ValueTask DisposeAsync()
        { cancellation.Cancel(); await sampling; cancellation.Dispose(); process.Dispose(); }
    }
}
