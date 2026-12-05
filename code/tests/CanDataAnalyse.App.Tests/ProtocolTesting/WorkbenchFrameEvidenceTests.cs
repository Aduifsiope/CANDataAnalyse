using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.Online;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Uses the actual workbench with a virtual CAN device only.")]
public sealed class WorkbenchFrameEvidenceTests
{
    [TestCase(980, 650)]
    [TestCase(1440, 880)]
    public void RawFrameEvidenceFitsTheActualWorkbenchWithoutShrinkingTheStepTable(int width, int height) => WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
    {
        var root = WorkbenchIntegrationTests.NewDirectory();
        WorkbenchIntegrationTests.Click(main, "ProtocolTestButton");
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        try
        {
            main.Width = width; main.Height = height;
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
            scenario.SendSubmitted = (send, _) => WorkbenchInjectionPageTests.Reply(scenario, send);
            await page.RunInjectionTestsAsync(WorkbenchInjectionPageTests.Request(page, root, workspace));
            var view = page.InjectionExecution!;
            var tabs = BmsInjectionFrameEvidenceTests.Descendants(view).OfType<TabControl>().Single();
            tabs.SelectedIndex = 1; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(view.StepsHeight, Is.GreaterThan(80));
            var steps = (DataGrid)view.FindName("ExecutionStepList");
            var selectedRow = (DataGridRow)steps.ItemContainerGenerator.ContainerFromItem(steps.SelectedItem);
            Assert.That(selectedRow, Is.Not.Null);
            Assert.That(((Border)selectedRow.Template.FindName("Selection", selectedRow)).Visibility, Is.EqualTo(Visibility.Visible));
            var tab = (TabItem)tabs.SelectedItem;
            var line = (Border)tab.Template.FindName("Line", tab);
            Assert.That(((SolidColorBrush)line.BorderBrush).Color, Is.EqualTo(Color.FromRgb(15, 98, 254)));
            Assert.That(view.EvidenceFrames.Count, Is.EqualTo(3));
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-frame-evidence"); Directory.CreateDirectory(output);
            var content = (FrameworkElement)main.Content;
            ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, Path.Combine(output, $"evidence-{width}-top.png"));
            var scroll = (ScrollViewer)((TabItem)tabs.Items[1]).Content;
            Assert.That(scroll.ScrollableWidth, Is.LessThanOrEqualTo(1));
            Assert.That(scroll.ViewportHeight, Is.GreaterThanOrEqualTo(120), "Evidence needs readable space, not only an unscrolled tab heading.");
            scroll.ScrollToEnd(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, Path.Combine(output, $"evidence-{width}-target.png"));
            Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });
}
