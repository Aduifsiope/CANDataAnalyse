using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Reflection;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.Devices.Adapters;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Shows actual windows; run separately to initialize the production App close policy.")]
[Category("WindowLifecycle")]
public sealed class OnlineWindowLifecycleTests
{
    [Test]
    public void ClosingTheConsoleDoesNotRestoreAnIntentionallyMinimizedOwner() =>
        ProtocolTestWindowTests.RunOnDispatcher(async () =>
        {
            if (Application.Current is null)
            {
                var application = new App(); application.InitializeComponent();
                application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
            var analysis = new Window { Width = 500, Height = 350 };
            var console = new OnlineCanConsoleWindow(composition.Workspace);
            try
            {
                analysis.Show(); console.Owner = analysis; console.Show();
                analysis.WindowState = WindowState.Minimized;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                console.Close();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.That(analysis.WindowState, Is.EqualTo(WindowState.Minimized));
            }
            finally
            {
                console.AllowApplicationClose(); console.Close();
                if (analysis is MainWindow main) await WorkbenchDevicePageTests.CloseMainAsync(main); else analysis.Close();
            }
        });

    [TestCase(WindowState.Normal)]
    [TestCase(WindowState.Maximized)]
    public void ClosingSettingsThenConsoleKeepsTheAnalysisWindowVisible(WindowState state) =>
        ProtocolTestWindowTests.RunOnDispatcher(async () =>
        {
            if (Application.Current is null)
            {
                var application = new App(); application.InitializeComponent();
                application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            Assert.That(Application.Current, Is.InstanceOf<App>(), "The production hide-on-close policy must be exercised.");
            await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
            var analysis = new MainWindow();
            typeof(MainWindow).GetField("_protocolRecoveryChecked", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(analysis, true);
            var console = new OnlineCanConsoleWindow(composition.Workspace);
            try
            {
                analysis.Show(); analysis.WindowState = state;
                console.Owner = analysis;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                for (var cycle = 0; cycle < 3; cycle++)
                {
                    console.Show(); console.Activate();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var closedSettings = false;
                    _ = console.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                    {
                        var settings = console.OwnedWindows.OfType<OnlineHistorySettingsWindow>().Single();
                        settings.Close(); closedSettings = true;
                    });
                    ((Button)console.FindName("ConsoleSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.That(closedSettings, Is.True);
                    console.Close();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await Task.Delay(50);
                    TestContext.WriteLine($"cycle={cycle}; analysis={analysis.WindowState}, visible={analysis.IsVisible}, active={analysis.IsActive}; console={console.IsVisible}");
                    Assert.That(console.IsVisible, Is.False);
                    Assert.That(analysis.IsVisible, Is.True);
                    Assert.That(analysis.WindowState, Is.EqualTo(state));
                    Assert.That(analysis.IsActive, Is.True, "Closing the tool window must return activation to analysis.");
                }
            }
            finally { console.AllowApplicationClose(); console.Close(); await WorkbenchDevicePageTests.CloseMainAsync(analysis); }
        });
}
