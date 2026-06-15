using System.Reflection;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Charting;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
public sealed class MainWindowLayoutTests
{
    [Test]
    public void MainWindowUsesV2WorkspaceStructure()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<TreeView>(window, "SignalTree"), Is.Not.Null);
            Assert.That(GetField<ChartWorkspaceControl>(window, "ChartWorkspace"), Is.Not.Null);
            Assert.That(
                GetField<Button>(window, "OpenProjectButton").IsEnabled,
                Is.False);
            Assert.That(
                GetField<Button>(window, "SaveProjectButton").IsEnabled,
                Is.False);
            Assert.That(
                GetField<Button>(window, "ExportPngButton").IsEnabled,
                Is.False);
            Assert.That(
                typeof(MainWindow).GetField(
                    "SelectedSignalsList",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(FindText(window, "曲线分析"), Is.False);
        });
    }

    [Test]
    public void ChartWorkspaceUsesCompactSignalValueColumn()
    {
        var control = new ChartWorkspaceControl();
        var column = (ColumnDefinition)typeof(ChartWorkspaceControl)
            .GetField(
                "SignalValueColumn",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;

        Assert.That(column.Width.Value, Is.LessThanOrEqualTo(200));
    }

    [Test]
    public void SignalTreeUsesRecyclingVirtualization()
    {
        var window = new MainWindow();
        var tree = GetField<TreeView>(window, "SignalTree");

        Assert.Multiple(() =>
        {
            Assert.That(VirtualizingPanel.GetIsVirtualizing(tree), Is.True);
            Assert.That(
                VirtualizingPanel.GetVirtualizationMode(tree),
                Is.EqualTo(VirtualizationMode.Recycling));
            Assert.That(ScrollViewer.GetCanContentScroll(tree), Is.True);
        });
    }

    [Test]
    public void ChartDisplayModeControlsAreOwnedOnlyByChartWorkspace()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(
                typeof(MainWindow).GetField(
                    "OverlayModeButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(
                typeof(MainWindow).GetField(
                    "StackedModeButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
        });
    }

    [Test]
    public void ProductionWindowsUseApplicationIcon()
    {
        var mainWindow = new MainWindow();
        var templateWindow = new CsvTemplateEditorWindow();
        var selectionWindow = new CsvTemplateSelectionWindow(
            new CsvTemplateLibrary(Path.Combine(
                Path.GetTempPath(),
                "CanDataAnalyse.Tests",
                Guid.NewGuid().ToString("N"))));

        Assert.Multiple(() =>
        {
            Assert.That(mainWindow.Icon, Is.Not.Null);
            Assert.That(templateWindow.Icon, Is.Not.Null);
            Assert.That(selectionWindow.Icon, Is.Not.Null);
        });
    }

    private static T GetField<T>(MainWindow window, string name)
        where T : class =>
        (T)typeof(MainWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static bool FindText(DependencyObject root, string text)
    {
        if (root is TextBlock textBlock && textBlock.Text == text)
        {
            return true;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindText(VisualTreeHelper.GetChild(root, index), text))
            {
                return true;
            }
        }

        return false;
    }
}
