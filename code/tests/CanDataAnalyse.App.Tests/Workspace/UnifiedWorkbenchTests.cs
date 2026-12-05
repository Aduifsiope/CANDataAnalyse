using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.ComponentModel;
using System.Windows.Threading;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class UnifiedWorkbenchTests
{
    [Test]
    public void ShellHostsAnActualAnalysisControlRatherThanAnotherWindow() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new MainWindow();
        try
        {
            var analysis = window.FindName("AnalysisWorkspace");
            Assert.That(analysis, Is.InstanceOf<UserControl>());
            Assert.That(analysis!.GetType().FullName, Is.EqualTo("CanDataAnalyse.App.Workspace.AnalysisWorkspaceControl"));
            Assert.That(typeof(MainWindow).GetField("_controller", BindingFlags.Instance | BindingFlags.NonPublic), Is.Null,
                "Analysis state belongs to the reusable page, not the shell.");
            foreach (var name in new[] { "CurveWorkspaceButton", "OnlineCanButton", "ProtocolTestButton" })
                Assert.That(window.FindName(name), Is.InstanceOf<Button>(), name);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [TestCase(980, 650)]
    [TestCase(1440, 880)]
    public void RepeatedAnalysisNavigationKeepsTheControllerChartAndSelection(int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new MainWindow();
        try
        {
            var analysis = window.FindName("AnalysisWorkspace") as UserControl;
            Assert.That(analysis, Is.Not.Null);
            var controller = Member<MainWorkspaceController>(analysis!, "_controller");
            var chart = (ChartWorkspaceControl)analysis!.FindName("ChartWorkspace");
            var search = (TextBox)analysis.FindName("SignalSearchBox");
            search.Text = "保留搜索";
            for (var i = 0; i < 30; i++)
                ((Button)window.FindName("CurveWorkspaceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(window.FindName("AnalysisWorkspace"), Is.SameAs(analysis));
            Assert.That(Member<MainWorkspaceController>(analysis, "_controller"), Is.SameAs(controller));
            Assert.That(analysis.FindName("ChartWorkspace"), Is.SameAs(chart));
            Assert.That(search.Text, Is.EqualTo("保留搜索"));
            var directory = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p1");
            Directory.CreateDirectory(directory);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(directory, $"analysis-{width}.png"));
            Assert.That(chart.ActualWidth, Is.GreaterThan(350));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Test]
    public void HostedAnalysisImportsAndGeneratesActualAscSamples() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var directory = Path.Combine(Path.GetTempPath(), "workbench-analysis-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var window = new MainWindow();
        try
        {
            var analysis = window.FindName("AnalysisWorkspace") as UserControl;
            Assert.That(analysis, Is.Not.Null);
            var dbc = Path.Combine(directory, "status.dbc"); var asc = Path.Combine(directory, "status.asc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 8 BMS\n SG_ Voltage : 0|8@1+ (2,3) [3|513] \"V\" ECU\n");
            await File.WriteAllTextAsync(asc, "date Wed Nov 11 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n0.0 1 100 Rx d 1 05\n0.1 1 100 Rx d 1 06\n0.2 1 100 Rx d 1 07\n");
            var import = analysis!.GetType().GetMethod("ImportFromFileButtonAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)import.Invoke(analysis, [(object)new[] { dbc, asc }])!;
            var controller = Member<MainWorkspaceController>(analysis, "_controller");
            controller.Messages.Single().Signals.Single().IsSelected = true;
            ((Button)analysis.FindName("GenerateChartButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Member<bool>(analysis, "_isGenerating") && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.That(controller.GeneratedSources, Has.Count.EqualTo(1));
            Assert.That(controller.GeneratedSources[0].Series.Values, Is.EqualTo(new[] { 13d, 15d, 17d }));
            Assert.That(((Button)analysis.FindName("ExportExcelButton")).IsEnabled, Is.True);
        }
        finally { window.Close(); Directory.Delete(directory, true); }
    });

    private static T Member<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    [Test]
    public void HidingAnalysisPausesDrawingButDoesNotCancelAnInFlightGeneration() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var loader = new HeldLoader(); var controller = new MainWorkspaceController(loader);
        var samples = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets", "chart-samples");
        var dbc = Path.Combine(samples, "chart-sample.dbc");
        controller.LoadDatabase(dbc, new DbcParserLibAdapter().ParseFile(dbc));
        foreach (var signal in controller.Messages.SelectMany(message => message.Signals)) signal.IsSelected = true;
        controller.SetLog(Path.Combine(samples, "chart-sample.asc"), null, null);
        var page = new AnalysisWorkspaceControl(controller); var host = new Window { Content = page };
        try
        {
            ((Button)page.FindName("GenerateChartButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            page.Visibility = Visibility.Collapsed; page.SetWorkspaceVisible(false);
            Assert.That(loader.Token.IsCancellationRequested, Is.False);
            Assert.That(Member<DispatcherTimer>(page, "_onlineChartTimer").IsEnabled, Is.False);
            Assert.That(Member<bool>(page, "_disposed"), Is.False);
            loader.Release.TrySetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Member<bool>(page, "_isGenerating") && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.That(Member<bool>(page, "_isGenerating"), Is.False);
            Assert.That(controller.GeneratedSources, Has.Count.EqualTo(3));
            Assert.That(loader.Token.IsCancellationRequested, Is.False);
            page.Visibility = Visibility.Visible; page.SetWorkspaceVisible(true);
            Assert.That(Member<DispatcherTimer>(page, "_onlineChartTimer").IsEnabled, Is.True);
            Assert.That(((Button)page.FindName("ExportExcelButton")).IsEnabled, Is.True);
        }
        finally { loader.Release.TrySetResult(); page.Dispose(); host.Close(); }
    });

    [Test]
    public void CanceledShellCloseKeepsTheAnalysisPageAliveAndFinalCloseDisposesItOnce() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new MainWindow(); var page = (AnalysisWorkspaceControl)window.FindName("AnalysisWorkspace");
        CancelEventHandler veto = (_, e) => e.Cancel = true;
        window.Closing += veto;
        window.Close();
        Assert.That(Member<bool>(page, "_disposed"), Is.False);
        window.Closing -= veto; window.Close();
        Assert.That(Member<bool>(page, "_disposed"), Is.True);
        page.Dispose();
        Assert.That(Member<DispatcherTimer>(page, "_onlineChartTimer").IsEnabled, Is.False);
        return Task.CompletedTask;
    });

    internal sealed class HeldLoader : IWorkspaceChartLoader
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; private set; }
        public async Task<ChartLogSeriesLoadResult> LoadAsync(CanDatabase database, LogParseRequest request,
            IEnumerable<SelectedSignal> selectedSignals, IProgress<LogParseProgress>? progress, CancellationToken cancellationToken)
        {
            Token = cancellationToken; Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await new WorkspaceChartLoader().LoadAsync(database, request, selectedSignals, progress, cancellationToken).ConfigureAwait(false);
        }
    }
}
