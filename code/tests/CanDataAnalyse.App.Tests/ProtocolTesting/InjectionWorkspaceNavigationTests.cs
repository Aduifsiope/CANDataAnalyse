using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using CanDataAnalyse.Devices.Adapters;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Shows actual workspaces; run separately with the production application.")]
public sealed class InjectionWorkspaceNavigationTests
{
    [Test]
    public void ShownShellRendersTheOfflineCurveInsideItsReusableAnalysisPage() => Run(async (app, main, tests) =>
    {
        main.Width = 980; main.Height = 700; main.Activate();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var chart = (ChartWorkspaceControl)main.FindName("ChartWorkspace");
        var start = new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        var signal = new SelectedSignal(0x100, CanFrameFormat.Standard, "Status", "Voltage", "V", "#2563EB", true);
        chart.SetSources([new ChartSeriesSource(new SignalTimeSeries(signal, new[] { (double)start, start + 1d, start + 2d }, new[] { 13d, 15d, 17d }))]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var adapter = (ScottPlotChartAdapter)typeof(ChartWorkspaceControl).GetField("_adapter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(chart)!;
        Assert.That(adapter.Plots.SelectMany(plot => plot.GetPlottables<ScottPlot.Plottables.SignalXY>()), Is.Not.Empty);
        Assert.That(chart.HasVisibleSeries, Is.True);
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p1");
        Directory.CreateDirectory(output);
        var content = (FrameworkElement)main.Content;
        ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, Path.Combine(output, "shown-analysis-980.png"));
    });

    [TestCase(WindowState.Normal)]
    [TestCase(WindowState.Maximized)]
    public void InjectionNavigationReusesThePageWhileTheShellChangesState(WindowState state) => Run(async (app, main, tests) =>
    {
        main.WindowState = state;
        Assert.That(Window.GetWindow(tests), Is.SameAs(main));
        Assert.That(app.Windows.OfType<ProtocolTestWindow>(), Is.Empty);
        var original = tests.Workspace.Document.Definition;
        main.Activate(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.That(main.IsActive, Is.True);
        Assert.That(tests.IsVisible, Is.True);
        Assert.That(tests.IsClosed, Is.False);
        Assert.That(tests.Workspace.Document.Definition, Is.SameAs(original));
        ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(Current(main), Is.SameAs(tests));
        Assert.That(tests.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(main.WindowState, Is.EqualTo(state));
    });

    [Test]
    public void NavigationButtonsReuseTheConsoleAndLeaveTheCaseAndSessionIntact() => Run(async (app, main, tests) =>
    {
        var home = tests.FindName("MainWorkspaceButton") as Button;
        var devices = tests.FindName("OpenOnlineDevicesButton") as Button;
        Assert.That(home, Is.Not.Null, "The injection workspace needs a direct analysis-window command.");
        Assert.That(devices, Is.Not.Null, "Device setup must be reachable without leaving the injection workspace.");
        Assert.That(home!.IsEnabled && devices!.IsEnabled, Is.True);
        var screenshots = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-navigation");
        Directory.CreateDirectory(screenshots);
        main.Width = 980; main.Height = 650;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)main.Content;
        ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, Path.Combine(screenshots, "navigation-980.png"));
        var toolbar = (WrapPanel)home.Parent;
        foreach (var button in toolbar.Children.OfType<Button>().Where(button => button.IsVisible))
            Assert.That(button.TranslatePoint(new Point(button.ActualWidth, 0), toolbar).X, Is.LessThanOrEqualTo(toolbar.ActualWidth + 1),
                "Toolbar commands must wrap inside the smallest supported window.");
        var original = tests.Workspace.Document.Definition;
        var workspace = tests.Workspace.OnlineWorkspace;
        devices!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var console = (OnlineCanWorkspaceControl)main.FindName("OnlineDeviceWorkspace");
        Assert.That(console.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Window.GetWindow(console), Is.SameAs(main));
        Assert.That(app.Windows.OfType<OnlineCanConsoleWindow>(), Is.Empty);
        devices.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(main.FindName("OnlineDeviceWorkspace"), Is.SameAs(console));
        ((Button)main.FindName("CurveWorkspaceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        devices.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(main.FindName("OnlineDeviceWorkspace"), Is.SameAs(console));
        Assert.That(console.Visibility, Is.EqualTo(Visibility.Visible));
        main.WindowState = WindowState.Minimized;
        home!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.That(main.IsVisible, Is.True); Assert.That(main.WindowState, Is.Not.EqualTo(WindowState.Minimized));
        Assert.That(main.IsActive, Is.True);
        Assert.That(main.AnalysisWorkspace.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(tests.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(tests.Workspace.Document.Definition, Is.SameAs(original));
        Assert.That(tests.Workspace.OnlineWorkspace, Is.SameAs(workspace));
    });

    private static InjectionTestWorkspaceControl Current(MainWindow main) => (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");

    [Test]
    public void ConsoleOpenedFromInjectionUsesTheCasesDbcRatherThanAnUnrelatedAnalysisDbc() => Run(async (app, main, tests) =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "m26-navigation-dbc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "injection.dbc");
            await File.WriteAllTextAsync(path, "BO_ 257 CaseStatus: 8 BMS\n SG_ State : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
            await tests.LoadDbcAsync(path);
            Assert.That(tests.Workspace.Database, Is.Not.Null);
            ((Button)tests.FindName("OpenOnlineDevicesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var console = (OnlineCanWorkspaceControl)main.FindName("OnlineDeviceWorkspace");
            Assert.That(typeof(OnlineCanWorkspaceControl).GetField("_database", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(console),
                Is.SameAs(tests.Workspace.Database));
        }
        finally { Directory.Delete(directory, true); }
    });

    private static void Run(Func<App, MainWindow, InjectionTestWorkspaceControl, Task> exercise) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        if (Application.Current is null) { var application = new App(); application.InitializeComponent(); }
        Assert.That(Application.Current, Is.InstanceOf<App>());
        var app = (App)Application.Current!; app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var runtimeField = typeof(App).GetField("_onlineCan", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var oldRuntime = runtimeField.GetValue(app); runtimeField.SetValue(app, composition);
        var main = new MainWindow(composition.Workspace);
        typeof(MainWindow).GetField("_protocolRecoveryChecked", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, true);
        InjectionTestWorkspaceControl? tests = null;
        try
        {
            main.Show(); app.MainWindow = main;
            ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tests = Current(main); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await exercise(app, main, tests);
        }
        finally
        {
            if (tests is not null) await tests.DisposeForTestsAsync();
            foreach (var console in app.Windows.OfType<OnlineCanConsoleWindow>().ToArray()) { console.AllowApplicationClose(); console.Close(); }
            await CanDataAnalyse.App.Tests.Online.WorkbenchDevicePageTests.CloseMainAsync(main); runtimeField.SetValue(app, oldRuntime);
        }
    });
}
