using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.Core.Dbc;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class AnalysisShutdownTests
{
    [Test]
    public void PreparingForExitCancelsAndAwaitsGenerationBeforeDisposal() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var loader = new UnifiedWorkbenchTests.HeldLoader(); var controller = new MainWorkspaceController(loader);
        var samples = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets", "chart-samples");
        var dbc = Path.Combine(samples, "chart-sample.dbc");
        controller.LoadDatabase(dbc, new DbcParserLibAdapter().ParseFile(dbc));
        foreach (var signal in controller.Messages.SelectMany(message => message.Signals)) signal.IsSelected = true;
        controller.SetLog(Path.Combine(samples, "chart-sample.asc"), null, null);
        var page = new AnalysisWorkspaceControl(controller); var host = new Window { Content = page };
        try
        {
            ((Button)page.FindName("GenerateChartButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.That(page.HasPendingGeneration, Is.True);
            await page.PrepareForCloseAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.That(loader.Token.IsCancellationRequested, Is.True);
            Assert.That(page.HasPendingGeneration, Is.False);
            Assert.That(typeof(AnalysisWorkspaceControl).GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page), Is.False);
        }
        finally { page.Dispose(); host.Close(); }
    });
}
