using System.Reflection;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;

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
                typeof(MainWindow).GetField(
                    "OpenProjectButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(
                typeof(MainWindow).GetField(
                    "SaveProjectButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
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
    public void ExportButtonTracksChartSourcesAndGenerationState()
    {
        var window = new MainWindow();
        var chart = GetField<ChartWorkspaceControl>(window, "ChartWorkspace");
        var exportButton = GetField<Button>(window, "ExportPngButton");

        chart.SetSources(new[] { Source() });
        var enabledWithSeries = exportButton.IsEnabled;

        typeof(MainWindow)
            .GetMethod(
                "SetGeneratingState",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { true });
        var disabledWhileGenerating = !exportButton.IsEnabled;

        typeof(MainWindow)
            .GetMethod(
                "SetGeneratingState",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { false });
        var reenabledAfterGeneration = exportButton.IsEnabled;

        chart.SetSources(Array.Empty<ChartSeriesSource>());

        Assert.Multiple(() =>
        {
            Assert.That(enabledWithSeries, Is.True);
            Assert.That(disabledWhileGenerating, Is.True);
            Assert.That(reenabledAfterGeneration, Is.True);
            Assert.That(exportButton.IsEnabled, Is.False);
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
        var exportWindow = new PngExportWindow(new Size(1280, 720));
        var selectionWindow = new CsvTemplateSelectionWindow(
            new CsvTemplateLibrary(Path.Combine(
                Path.GetTempPath(),
                "CanDataAnalyse.Tests",
                Guid.NewGuid().ToString("N"))));

        Assert.Multiple(() =>
        {
            Assert.That(mainWindow.Icon, Is.Not.Null);
            Assert.That(templateWindow.Icon, Is.Not.Null);
            Assert.That(exportWindow.Icon, Is.Not.Null);
            Assert.That(selectionWindow.Icon, Is.Not.Null);
        });
    }

    private static ChartSeriesSource Source()
    {
        var signal = new SelectedSignal(
            0x100,
            CanFrameFormat.Standard,
            "Message",
            "Signal",
            "unit",
            "#2563EB",
            true);
        return new ChartSeriesSource(
            new SignalTimeSeries(
                signal,
                new[] { 0d, 1d },
                new[] { 1d, 2d }));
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
