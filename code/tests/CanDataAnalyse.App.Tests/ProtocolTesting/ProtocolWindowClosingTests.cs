using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolWindowClosingTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ActualCloseDoesNotReenterTheWpfClosingEvent(bool rendered) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try
        {
            window.Show();
            if (rendered) await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.Close();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Does.Not.Contain("WindowInteropHelper"));
            Assert.That(window.IsClosed, Is.True, "The actual window Close path must complete without pre-disposal.");
            Assert.That(window.IsVisible, Is.False);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void RepeatedCloseRequestsCompleteOnlyOneActualClose() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(); var closedCount = 0;
        window.Closed += (_, _) => closedCount++;
        try
        {
            window.Show(); window.Close(); window.Close();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Does.Not.Contain("WindowInteropHelper"));
            Assert.That(window.IsClosed, Is.True); Assert.That(closedCount, Is.EqualTo(1));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void ClosingAfterAStoredRunReleasesTheResultReader() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var root = Path.Combine(Path.GetTempPath(), "actual-close-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var source = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets", "protocol-tests", "greenway-m24", "demo");
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        var window = new ProtocolTestWindow();
        try
        {
            window.Show();
            await window.OpenCaseFileAsync(Path.Combine(root, "Greenway_AllFeatures.cantest.json"));
            await window.LoadDbcAsync(Path.Combine(root, "Greenway_Matrix_Protocol.dbc")); window.SetInput(Path.Combine(root, "Greenway_AllFeatures.asc"));
            await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(window.Workspace.Results, Is.Not.Null);
            window.Close(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Does.Not.Contain("WindowInteropHelper"));
            Assert.That(window.IsClosed, Is.True);
            Directory.Delete(root, true);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    });

    [Test]
    public void MainWindowCloseCanAwaitTheProtocolWindowWithoutReenteringItsOwnClose() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var main = new MainWindow(); ProtocolTestWindow? window = null;
        var errors = new List<Exception>();
        void OnException(object sender, DispatcherUnhandledExceptionEventArgs args) { errors.Add(args.Exception); args.Handled = true; }
        main.Dispatcher.UnhandledException += OnException;
        try
        {
            main.Show(); ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window = main.OwnedWindows.OfType<ProtocolTestWindow>().Single();
            await main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            main.Close(); await main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(errors, Is.Empty, "Owner close must not call Close recursively within its Closing event.");
            Assert.That(window.IsClosed, Is.True); Assert.That(main.IsVisible, Is.False);
        }
        finally
        {
            if (window is not null) { await window.DisposeForTestsAsync(); window.Close(); }
            main.Close(); main.Dispatcher.UnhandledException -= OnException;
        }
    });
}
