using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;
using ScottPlot.Plottables;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Uses the real workbench with virtual CAN devices only.")]
public sealed class WorkbenchIntegrationTests
{
    [TestCase(3_000)]
    [TestCase(60_000)]
    public void ShowingAHiddenLiveChartDoesNotBlockNavigation(int count) => WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
    {
        var root = NewDirectory();
        Click(main, "ProtocolTestButton"); var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
            await Import(main.AnalysisWorkspace, page.Workspace.DbcPath!);
            Field<MainWorkspaceController>(main.AnalysisWorkspace, "_controller").Messages.Single().Signals.Single().IsSelected = true;
            Click(main, "CurveWorkspaceButton"); Click(main, "OnlineChartButton"); Click(main, "OnlineCanButton");
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(1, count).Select(i =>
                CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [(byte)(i % 256)]).WithDeviceTimestamp((uint)i)).ToArray());
            await Until(() => workspace.DisplayPump.LastSequence == count);
            var watch = Stopwatch.StartNew(); Click(main, "CurveWorkspaceButton");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            watch.Stop();
            TestContext.WriteLine($"Hidden chart recovery: {count} samples, {watch.Elapsed.TotalMilliseconds:F1} ms");
            Assert.That(watch.Elapsed.TotalMilliseconds, Is.LessThan(1000));
            await Until(() => LoggerPointCount(main) == count);
            var chart = (ChartWorkspaceControl)main.AnalysisWorkspace.FindName("ChartWorkspace");
            var viewport = Field<ScottPlotChartAdapter>(chart, "_adapter").GetCurrentViewport(800);
            Assert.That(viewport.EndSeconds, Is.EqualTo((count - 1) / 1000d).Within(.001), "Following must frame the last real point, not an empty future range.");
            Assert.That(viewport.StartSeconds, Is.LessThanOrEqualTo(0));
            if (count == 60_000)
            {
                var content = (FrameworkElement)main.Content;
                ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight,
                    Path.Combine(OutputDirectory(), "live-chart-after-navigation.png"));
            }
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void OfflineAnalysisSurvivesThreePageNavigationAndExportsTheSamePhysicalSamples(bool csv) => WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
    {
        var root = NewDirectory();
        InjectionTestWorkspaceControl? injection = null;
        try
        {
            var dbc = Path.Combine(root, "analysis.dbc"); var log = Path.Combine(root, csv ? "analysis.csv" : "analysis.asc");
            await File.WriteAllTextAsync(dbc, "BO_ 512 Analysis: 1 ECU\n SG_ Voltage : 0|8@1+ (2,3) [3|513] \"V\" ECU\n");
            await File.WriteAllTextAsync(log, csv ? "time,id,dlc,data\n0.0,200,1,05\n0.1,200,1,06\n0.2,200,1,07\n" :
                "date Wed Nov 11 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n0.0 1 200 Rx d 1 05\n0.1 1 200 Rx d 1 06\n0.2 1 200 Rx d 1 07\n");
            await Import(main.AnalysisWorkspace, csv ? [dbc] : [dbc, log]);
            var controller = Field<MainWorkspaceController>(main.AnalysisWorkspace, "_controller");
            CsvTemplate? template = null;
            if (csv)
            {
                template = new("工作台综合验证", CsvFileEncoding.Utf8, ",", 1, new(1, 2, 3, 4),
                    CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
                var path = Path.Combine(root, "analysis.cantemplate"); new CsvTemplateSerializer().Save(path, template);
                controller.SetLog(log, template, path);
                var matched = new CsvTemplateMatchValidator().Validate(log, template);
                Assert.That(matched.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
                controller.UpdateCsvTemplateMatch(matched);
            }
            controller.Messages.Single().Signals.Single().IsSelected = true;
            Click(main, "GenerateChartButton");
            await Until(() => !Field<bool>(main.AnalysisWorkspace, "_isGenerating"));
            var sources = controller.GeneratedSources;
            var chart = (ChartWorkspaceControl)main.FindName("ChartWorkspace");
            chart.SetMeasurementInterval(sources[0].Series.Timestamps[0], sources[0].Series.Timestamps[^1]);
            Click(main, "ProtocolTestButton"); injection = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
            await WorkbenchInjectionPageTests.ConfigureCase(injection, root, false);
            var analysisDbc = controller.Database; var injectionDbc = injection.Workspace.Database;
            for (var i = 0; i < 30; i++) Cycle(main);
            Assert.That(controller.GeneratedSources, Is.SameAs(sources));
            if (csv) Assert.That(controller.CsvTemplate, Is.SameAs(template));
            Assert.That(sources.Single().Series.Values, Is.EqualTo(new[] { 13d, 15d, 17d }));
            Assert.That(controller.SelectedSignals.Count, Is.EqualTo(1));
            Assert.That(controller.Database, Is.SameAs(analysisDbc).And.Not.SameAs(injectionDbc));
            Assert.That(injection.Workspace.Database, Is.SameAs(injectionDbc));
            Assert.That(((TextBlock)chart.FindName("MeasurementCursorStatusText")).Text, Does.Contain("ΔT"));
            var output = Path.Combine(OutputDirectory(), "exports-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            chart.ExportPng(Path.Combine(output, "offline-after-navigation.png"), new(980, 650));
            var workbook = Path.Combine(output, "offline-after-navigation.xlsx");
            new ExcelDataExporter().Export(workbook, sources);
            using var archive = ZipFile.OpenRead(workbook);
            using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var sheet = await reader.ReadToEndAsync();
            foreach (var value in new[] { 13, 15, 17 }) Assert.That(sheet, Does.Contain($"<v>{value}</v>"));
            Assert.That(workspace.ActiveSession, Is.Not.Null);
            Assert.That(scenario.SendCallCount, Is.Zero);
        }
        finally { if (injection is not null) await injection.DisposeAsync(); Directory.Delete(root, true); }
    });

    [Test]
    public void NavigationDoesNotChangeInjectionEvidenceOrDelayRealTimeResponseUntilTheLastStep()
    {
        var evidence = new List<string>();
        foreach (var navigate in new[] { false, true })
            WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
            {
                var root = NewDirectory();
                Click(main, "ProtocolTestButton"); var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
                Task<StoredBmsInjectionRun>? running = null;
                try
                {
                    await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
                    var definition = page.Workspace.Document.Definition;
                    var dbcPath = page.Workspace.DbcPath!;
                    var item = definition.InjectionSuite!.Tests.Single();
                    var second = item.Steps[0] with { Id = Guid.NewGuid(), DelayAfterPreviousMilliseconds = TestOperand.Numeric(200) };
                    page.SetDefinition(definition with { InjectionSuite = definition.InjectionSuite with { Tests = [item with { Steps = [item.Steps[0], second] }] } });
                    await page.LoadDbcAsync(dbcPath);
                    await page.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
                    await Import(main.AnalysisWorkspace, page.Workspace.DbcPath!);
                    Field<MainWorkspaceController>(main.AnalysisWorkspace, "_controller").Messages.Single().Signals.Single().IsSelected = true;
                    Click(main, "CurveWorkspaceButton"); Click(main, "OnlineChartButton");
                    var initialSubscriptions = SubscriptionCount(workspace.ActiveSession!);
                    var requests = new List<string>();
                    scenario.SendSubmitted = (send, _) =>
                    {
                        lock (requests) requests.Add(Convert.ToHexString(send.Frame.Data.ToArray()));
                        var rawTime = (uint)(scenario.Clock.Capture().MonotonicTicks / TimeSpan.TicksPerMillisecond);
                        var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
                        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(rawTime),
                            CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(rawTime)]);
                    };
                    running = page.RunInjectionTestsAsync(WorkbenchInjectionPageTests.Request(page, root, workspace));
                    await Until(() => page.Workspace.InjectionProgress?.Latest is { Stage: BmsInjectionRunStage.Interval, Response.State: BmsInjectionResponseState.Passed });
                    Assert.That(scenario.SendCallCount, Is.EqualTo(2), "The business response must pass before the final injection is sent.");
                    var before = page.Workspace.InjectionProgress!.Latest!.Response;
                    if (navigate) for (var i = 0; i < 30; i++) { Cycle(main); await Task.Delay(5); }
                    else await Task.Delay(150);
                    Assert.That(scenario.SendCallCount, Is.EqualTo(2), "Only host time elapsed after confirmation can release the next step.");
                    scenario.Clock.Advance(TimeSpan.FromMilliseconds(200));
                    var saved = await running.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.That(saved.IsFinalized, Is.True, saved.ErrorCode);
                    var result = saved.Execution.Tests.Single();
                    Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed), JsonSerializer.Serialize(result));
                    Assert.That(result.Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
                    Assert.That(result.Response.ObservationSeconds, Is.EqualTo(before!.ObservationSeconds));
                    Assert.That(scenario.SendCallCount, Is.EqualTo(3));
                    Assert.That(SubscriptionCount(workspace.ActiveSession!), Is.EqualTo(initialSubscriptions));
                    Click(main, "CurveWorkspaceButton");
                    await Until(() => LoggerPointCount(main) == 3);
                    Assert.That(workspace.DisplayPump.Model.Drain(-1, int.MaxValue).TimeAnchor, Is.Not.Null);
                    Assert.That(workspace.RecordingSnapshot!.FrameCount, Is.EqualTo(9));
                    evidence.Add(JsonSerializer.Serialize(new { saved.Execution.End, result.Code,
                        result.Response.State, result.Response.ConfirmationSeconds, result.Response.DeadlineSeconds,
                        result.Response.ObservationSeconds, result.Response.Target?.NumericValue, Requests = requests.ToArray(),
                        RecordedFrames = workspace.RecordingSnapshot.FrameCount }));
                }
                finally
                {
                    if (running is { IsCompleted: false }) { page.Workspace.Cancel(); await running; }
                    await page.DisposeAsync(); Directory.Delete(root, true);
                }
            });
        Assert.That(evidence[1], Is.EqualTo(evidence[0]), "Page switching must not alter wire requests, physical results or saved timing evidence.");
        File.WriteAllText(Path.Combine(OutputDirectory(), "navigation-evidence-comparison.json"), evidence[0]);
    }

    internal static string NewDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "workbench-p5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); return root;
    }
    internal static string OutputDirectory()
    {
        var root = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p5");
        Directory.CreateDirectory(root); return root;
    }
    internal static void Click(MainWindow main, string name) => ((Button)main.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static void Cycle(MainWindow main)
    { Click(main, "OnlineCanButton"); Click(main, "ProtocolTestButton"); Click(main, "CurveWorkspaceButton"); }
    internal static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    internal static Task Import(AnalysisWorkspaceControl page, params string[] paths) =>
        (Task)page.GetType().GetMethod("ImportFromFileButtonAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [paths])!;
    internal static int SubscriptionCount(OnlineCanSession session)
    {
        var hub = session.Frames;
        lock (Field<object>(hub, "_gate")) return Field<IDictionary>(hub, "_subscriptions").Count;
    }
    internal static int LoggerPointCount(MainWindow main)
    {
        var chart = (ChartWorkspaceControl)main.AnalysisWorkspace.FindName("ChartWorkspace");
        var adapter = Field<ScottPlotChartAdapter>(chart, "_adapter");
        return adapter.Plots.SelectMany(plot => plot.GetPlottables<DataLogger>()).Where(logger => logger.LineWidth > 0).Sum(logger => logger.Data.Coordinates.Count);
    }
    internal static async Task Until(Func<bool> ready)
    {
        var deadline = Stopwatch.StartNew();
        while (!ready()) { if (deadline.Elapsed > TimeSpan.FromSeconds(8)) Assert.Fail("The integrated workbench did not reach its expected state."); await Task.Delay(10); }
    }
}
