using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.Online;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Uses the real workbench and a virtual CAN device for report UI only.")]
public sealed class InjectionReportWindowTests
{
    [Test]
    public void ClosingThePageWaitsForReportCancellationAndReleasesTheDialog() => WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
    {
        var root = WorkbenchIntegrationTests.NewDirectory();
        WorkbenchIntegrationTests.Click(main, "ProtocolTestButton");
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
            scenario.SendSubmitted = (send, _) => WorkbenchInjectionPageTests.Reply(scenario, send);
            await page.RunInjectionTestsAsync(WorkbenchInjectionPageTests.Request(page, root, workspace));
            ((Button)page.FindName("ExportReportsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var window = main.OwnedWindows.OfType<BmsInjectionReportExportWindow>().Single();
            var parent = Path.Combine(root, "reports"); window.ParentBox.Text = parent; window.PdfBox.IsChecked = true;
            var pending = window.ExportAsync();
            await page.DisposeAsync(); await pending;
            Assert.That(window.IsVisible, Is.False);
            Assert.That(main.OwnedWindows.OfType<BmsInjectionReportExportWindow>(), Is.Empty);
            if (Directory.Exists(parent))
                Assert.That(Directory.GetDirectories(parent, ".injection-report-*"), Is.Empty);
            if (window.Result is { } completed) Assert.That(File.Exists(Path.Combine(completed.DirectoryPath, "report.json")), Is.True);
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    [TestCase(440, 360)]
    [TestCase(680, 460)]
    public void CompletedInjectionExposesReportExportWithoutUsingTheRetiredRuleReport(int width, int height) => WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
    {
        var root = WorkbenchIntegrationTests.NewDirectory();
        WorkbenchIntegrationTests.Click(main, "ProtocolTestButton");
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
            scenario.SendSubmitted = (send, _) => WorkbenchInjectionPageTests.Reply(scenario, send);
            var saved = await page.RunInjectionTestsAsync(WorkbenchInjectionPageTests.Request(page, root, workspace));
            var export = (Button)page.FindName("ExportReportsButton");
            Assert.That(export.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(export.IsEnabled, Is.True);
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var window = main.OwnedWindows.OfType<BmsInjectionReportExportWindow>().Single();
            window.Width = width; window.Height = height;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.That(window.Owner, Is.SameAs(main));
            Assert.That(window.ResultDirectory, Is.EqualTo(saved.DirectoryPath));
            Assert.That(window.ExportButton.IsEnabled, Is.False);
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-injection-reports");
            Directory.CreateDirectory(output);
            var content = (FrameworkElement)window.Content;
            ProtocolTestWindowTests.Render(window, (int)(content.ActualWidth + content.Margin.Left + content.Margin.Right),
                (int)(content.ActualHeight + content.Margin.Top + content.Margin.Bottom), Path.Combine(output, $"dialog-{width}.png"));
            var bounds = window.ExportButton.TransformToAncestor(content).TransformBounds(new Rect(window.ExportButton.RenderSize));
            Assert.That(bounds.Right, Is.LessThanOrEqualTo(content.ActualWidth + 1));
            Assert.That(bounds.Bottom, Is.LessThanOrEqualTo(content.ActualHeight + 1));
            window.ParentBox.Text = Path.Combine(root, "reports"); window.ExcelBox.IsChecked = true;
            Assert.That(window.ExportButton.IsEnabled, Is.True);
            await window.ExportAsync();
            Assert.That(window.Result, Is.Not.Null, window.Status.Text);
            Assert.That(File.Exists(window.Result!.Files.Single()), Is.True);
            window.Close();
            await workspace.DisconnectAsync();
            await page.OpenInjectionResultsAsync(saved.DirectoryPath);
            ((TextBox)page.FindName("CaseNameBox")).Text = "修改草稿不改变历史报告";
            Assert.That(export.IsEnabled, Is.True);
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window = main.OwnedWindows.OfType<BmsInjectionReportExportWindow>().Single();
            Assert.That(window.ResultDirectory, Is.EqualTo(saved.DirectoryPath));
            window.ParentBox.Text = Path.Combine(root, "history-reports"); window.PdfBox.IsChecked = true;
            await window.ExportAsync();
            Assert.That(window.Result?.RunId, Is.EqualTo(saved.RunId), window.Status.Text);
            await window.DisposeAsync();
            ((TabControl)page.FindName("WorkspaceTabs")).SelectedItem = page.FindName("RulesTab");
            Assert.That(export.IsEnabled, Is.False, "Editing is not a report input.");
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });
}
