using System.Reflection;
using System.IO;
using System.Threading;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
public sealed class MainWindowLayoutTests
{
    private HashSet<MainWindow> existingWindows = [];
    [SetUp]
    public void UseChineseUiBaseline()
    {
        var application = Application.Current ?? new Application();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        existingWindows = application.Windows.OfType<MainWindow>().ToHashSet();
        // These assertions use Chinese copy, independently of earlier fixtures' language selection.
        if (LocalizationRuntime.IsInitialized) LocalizationRuntime.Current.ChangeLanguage(AppLanguage.SimplifiedChinese);
    }

    [TearDown]
    public void ReleaseTheShellAndItsBackgroundTimers()
    {
        foreach (var window in Application.Current.Windows.OfType<MainWindow>().Where(window => !existingWindows.Contains(window)).ToArray())
            window.Close();
    }

    [Test]
    public void CsvTemplateButtonsUseTheirDedicatedClickHandlers()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "Workspace/AnalysisWorkspaceControl.xaml"));
        var buttons = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .ToDictionary(
                element => (string?)element.Attribute(x + "Name") ?? string.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(
                (string?)buttons["CsvTemplateButton"].Attribute("Click"),
                Is.EqualTo("CsvTemplate_Click"));
            Assert.That(
                (string?)buttons["EditCsvTemplateButton"].Attribute("Click"),
                Is.EqualTo("EditCsvTemplate_Click"));
            Assert.That(
                (string?)buttons["GenerateChartButton"].Attribute("Style"),
                Is.EqualTo("{StaticResource PrimaryCommandButtonStyle}"));
            Assert.That(
                (string?)buttons["GenerateChartButton"].Attribute("ToolTip"),
                Is.EqualTo("{DynamicResource Main.Generate.ToolTip}"));
            Assert.That(
                (string?)document.Root?.Attribute("PreviewKeyDown"),
                Is.EqualTo("AnalysisWorkspace_PreviewKeyDown"));
        });
    }

    [Test]
    public void MainWindowUsesV2WorkspaceStructure()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<TreeView>(window, "SignalTree"), Is.Not.Null);
            Assert.That(GetField<ChartWorkspaceControl>(window, "ChartWorkspace"), Is.Not.Null);
            Assert.That(
                typeof(AnalysisWorkspaceControl).GetField(
                    "OpenProjectButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(
                typeof(AnalysisWorkspaceControl).GetField(
                    "SaveProjectButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(
                GetField<Button>(window, "ExportPngButton").IsEnabled,
                Is.False);
            Assert.That(
                GetField<Button>(window, "ExportExcelButton").IsEnabled,
                Is.False);
            Assert.That(
                typeof(AnalysisWorkspaceControl).GetField(
                    "SelectedSignalsList",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(FindText(window.AnalysisWorkspace, "曲线分析"), Is.False);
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

        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "SetGeneratingState",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window.AnalysisWorkspace, new object[] { true });
        var disabledWhileGenerating = !exportButton.IsEnabled;

        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "SetGeneratingState",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window.AnalysisWorkspace, new object[] { false });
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
    public void ExcelExportButtonTracksGeneratedResultAndFollowState()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        var exportButton = GetField<Button>(window, "ExportExcelButton");

        controller.SetGeneratedSources(new[] { Source() });
        InvokePrivate(window, "RefreshExportAvailability");
        var enabledWithGeneratedResult = exportButton.IsEnabled;

        SetField(window, "_isFollowing", true);
        InvokePrivate(window, "RefreshExportAvailability");
        var disabledWhileFollowing = !exportButton.IsEnabled;

        SetField(window, "_isFollowing", false);
        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "SetGeneratingState",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window.AnalysisWorkspace, new object[] { true });
        var disabledWhileGenerating = !exportButton.IsEnabled;

        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "SetGeneratingState",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window.AnalysisWorkspace, new object[] { false });
        controller.ClearGeneratedResult();
        InvokePrivate(window, "RefreshExportAvailability");

        Assert.Multiple(() =>
        {
            Assert.That(enabledWithGeneratedResult, Is.True);
            Assert.That(disabledWhileFollowing, Is.True);
            Assert.That(disabledWhileGenerating, Is.True);
            Assert.That(exportButton.IsEnabled, Is.False);
        });
    }

    [Test]
    public void FollowAvailabilityRefreshAlsoDisablesExcelExport()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        controller.SetGeneratedSources(new[] { Source() });
        InvokePrivate(window, "RefreshExportAvailability");
        Assert.That(GetField<Button>(window, "ExportExcelButton").IsEnabled, Is.True);

        SetField(window, "_isFollowing", true);
        InvokePrivate(window, "RefreshFollowAvailability");

        Assert.That(GetField<Button>(window, "ExportExcelButton").IsEnabled, Is.False);
    }

    [Test]
    public void FollowDetailsAreCollapsedUntilFollowingStarts()
    {
        var window = new MainWindow();
        var activePanel = GetField<StackPanel>(window, "FollowActivePanel");

        InvokePrivate(window, "RefreshFollowAvailability");
        var collapsedWhileStopped = activePanel.Visibility == Visibility.Collapsed;
        var compactBadgeVisibleWhileStopped =
            GetField<Border>(window, "FollowCompactStateBadge").Visibility == Visibility.Visible;

        SetField(window, "_isFollowing", true);
        InvokePrivate(window, "RefreshFollowAvailability");

        Assert.Multiple(() =>
        {
            Assert.That(collapsedWhileStopped, Is.True);
            Assert.That(compactBadgeVisibleWhileStopped, Is.True);
            Assert.That(activePanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(GetField<Border>(window, "FollowCompactStateBadge").Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(GetField<Button>(window, "StartFollowButton").Visibility, Is.EqualTo(Visibility.Collapsed));
        });
    }

    [Test]
    public void FollowWindowRenderDoesNotReplaceFullExportSources()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());
        var fullSource = Source(
            new[] { 0d, 60d, 120d },
            new[] { 1d, 2d, 3d });
        var windowedSource = Source(
            new[] { 60d, 120d },
            new[] { 2d, 3d });
        var windowedResult = FollowResult(
            totalLines: 120,
            sources: new[] { windowedSource });

        controller.SetGeneratedSources(new[] { fullSource });
        SetField(window, "_isFollowing", true);
        SetField(window, "_liveSession", session);
        SetField(window, "_pendingFollowRenderResult", windowedResult);
        SetField(window, "_pendingFollowRenderSession", session);
        SetField(window, "_pendingFollowRenderWindow", TimeSpan.FromSeconds(60));
        SetField(window, "_pendingFollowRenderLatestActive", true);

        InvokePrivate(window, "FlushPendingFollowRender");

        var exportedSeries = controller.GeneratedSources.Single().Series;
        Assert.That(exportedSeries.Timestamps, Is.EqualTo(new[] { 0d, 60d, 120d }));
    }

    [Test]
    public void StopFollowRestoresFullExportSourcesFromLiveSession()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        var session = new LiveChartLogSeriesSession(
            FollowDatabase(),
            new LogParseRequest("sample.asc"),
            new[] { FollowSelectedSignal() });
        session.AppendLines(new[]
        {
            "0.000000 1 100 Rx d 1 01",
            "60.000000 1 100 Rx d 1 02",
            "120.000000 1 100 Rx d 1 03"
        });
        controller.SetGeneratedSources(new[]
        {
            Source(
                new[] { 60d, 120d },
                new[] { 2d, 3d })
        });
        SetField(window, "_isFollowing", true);
        SetField(window, "_liveSession", session);

        InvokePrivate(window, "StopFollow_Click", window, new RoutedEventArgs());

        var exportedSeries = controller.GeneratedSources.Single().Series;
        Assert.Multiple(() =>
        {
            var origin = exportedSeries.Timestamps[0];
            Assert.That(
                exportedSeries.Timestamps.Select(timestamp => timestamp - origin),
                Is.EqualTo(new[] { 0d, 60d, 120d }));
            Assert.That(exportedSeries.Values, Is.EqualTo(new[] { 1d, 2d, 3d }));
            Assert.That(GetField<Button>(window, "ExportExcelButton").IsEnabled, Is.True);
        });
    }

    [Test]
    public void ChartWorkspaceSignalValueColumnFitsLegendControls()
    {
        var control = new ChartWorkspaceControl();
        var column = (ColumnDefinition)typeof(ChartWorkspaceControl)
            .GetField(
                "SignalValueColumn",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;

        Assert.Multiple(() =>
        {
            Assert.That(column.Width.Value, Is.EqualTo(310));
            Assert.That(column.MinWidth, Is.EqualTo(260));
            Assert.That(column.MaxWidth, Is.EqualTo(420));
        });
    }

    [Test]
    public void ChartWorkspaceSignalRowsGiveNamesFullWidthAndPlaceUnitAboveLineWidth()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "Charting",
            "ChartWorkspaceControl.xaml"));
        var namedElements = document
            .Descendants()
            .Where(element => element.Attribute(x + "Name") is not null)
            .ToDictionary(element => (string)element.Attribute(x + "Name")!);
        var signalName = namedElements["SignalDisplayNameText"];
        var signalNameViewbox = namedElements["SignalDisplayNameViewbox"];
        var unit = namedElements["SignalUnitText"];
        var lineWidth = namedElements["SignalLineWidthButton"];

        Assert.Multiple(() =>
        {
            Assert.That((string?)signalName.Attribute("TextWrapping"), Is.EqualTo("NoWrap"));
            Assert.That((string?)signalName.Attribute("TextTrimming"), Is.EqualTo("None"));
            Assert.That((string?)signalNameViewbox.Attribute("StretchDirection"), Is.EqualTo("DownOnly"));
            Assert.That((string?)signalNameViewbox.Attribute("HorizontalAlignment"), Is.EqualTo("Left"));
            Assert.That(
                (string?)unit.Attribute("Grid.Column"),
                Is.EqualTo((string?)lineWidth.Attribute("Grid.Column")));
            Assert.That((string?)unit.Attribute("Grid.ColumnSpan"), Is.EqualTo("2"));
            Assert.That((string?)unit.Attribute("Grid.Row"), Is.EqualTo("0"));
            Assert.That((string?)lineWidth.Attribute("Grid.Row"), Is.EqualTo("1"));
            Assert.That((string?)unit.Attribute("HorizontalAlignment"), Is.EqualTo("Stretch"));
        });
    }

    [Test]
    public void TickAlignmentRowsStretchToMatchHeaderColumns()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "Charting",
            "ChartWorkspaceControl.xaml"));
        var listBox = document
            .Descendants()
            .Single(element =>
                (string?)element.Attribute(x + "Name") == "YAxisTickAlignmentItemsControl");
        var stretchSetter = listBox
            .Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "HorizontalContentAlignment");

        Assert.That((string?)stretchSetter?.Attribute("Value"), Is.EqualTo("Stretch"));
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
    public void SignalPanelStartsExpandedAndExposesM10Controls()
    {
        var window = new MainWindow();
        var headerGrid = GetField<Grid>(window, "SignalPanelHeaderGrid");
        var collapseButton = GetField<Button>(window, "CollapseSignalPanelButton");

        Assert.Multiple(() =>
        {
            Assert.That(GetField<CheckBox>(window, "OnlySelectedSignalsCheckBox"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ClearSignalSearchButton"), Is.Not.Null);
            Assert.That(collapseButton, Is.Not.Null);
            Assert.That(GetField<Button>(window, "ExpandSignalPanelButton"), Is.Not.Null);
            Assert.That(headerGrid.ColumnDefinitions, Has.Count.EqualTo(3));
            Assert.That(Grid.GetColumn(GetField<TextBlock>(window, "SelectedSignalCountText")), Is.EqualTo(1));
            Assert.That(Grid.GetColumn(collapseButton), Is.EqualTo(2));
            Assert.That(collapseButton.Width, Is.GreaterThanOrEqualTo(34));
            Assert.That(collapseButton.Height, Is.GreaterThanOrEqualTo(32));
            Assert.That(collapseButton.FontSize, Is.GreaterThanOrEqualTo(16));
            Assert.That(GetField<Border>(window, "SignalPanelContent").Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(GetField<Border>(window, "SignalPanelCollapsedRail").Visibility, Is.EqualTo(Visibility.Collapsed));
        });
    }

    [Test]
    public void RoundedComboBoxesRenderLabelsInFullWidthDropDowns()
    {
        var document = XDocument.Load(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "App.xaml"));
        var selectedItemPresenter = document
            .Descendants()
            .Single(element =>
                element.Name.LocalName == "ContentPresenter" &&
                ((string?)element.Attribute("Content"))?.Contains(
                    "SelectionBoxItem",
                    StringComparison.Ordinal) == true);

        Assert.That(
            (string?)selectedItemPresenter.Attribute("ContentTemplate"),
            Does.Contain("SelectionBoxItemTemplate"));

        var popup = document
            .Descendants()
            .Single(element =>
                element.Name.LocalName == "Popup" &&
                (string?)element.Attribute(
                    XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "PART_Popup");
        var popupBorder = popup.Elements().Single(element => element.Name.LocalName == "Border");

        Assert.Multiple(() =>
        {
            Assert.That(
                (string?)popupBorder.Attribute("Width"),
                Does.Contain("ActualWidth"));
            Assert.That(
                (string?)popupBorder.Attribute("HorizontalAlignment"),
                Is.EqualTo("Stretch"));
        });
    }

    [Test]
    public void CsvTemplateEditorSeparatesFrameFormatAndFrameTypeMappings()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "CsvTemplates",
            "CsvTemplateEditorWindow.xaml"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("CsvEditor.FrameFormatAliasesTitle"));
            Assert.That(source, Does.Contain("CsvEditor.FrameFormatAliasesHint"));
            Assert.That(source, Does.Contain("CsvEditor.FrameKindAliasesTitle"));
            Assert.That(source, Does.Contain("CsvEditor.FrameKindAliasesHint"));
        });
    }

    [Test]
    public void SignalPanelExposesIdAndAlphabeticalSortModes()
    {
        var window = new MainWindow();
        var sortMode = GetField<ComboBox>(window, "SignalSortModeComboBox");

        Assert.Multiple(() =>
        {
            Assert.That(sortMode.Items, Has.Count.EqualTo(2));
            Assert.That(sortMode.SelectedIndex, Is.Zero);
            Assert.That(
                sortMode.Items.Cast<ComboBoxItem>().Select(item => item.Tag),
                Is.EqualTo(new[] { "Id", "Alphabetical" }));
        });
    }

    [Test]
    public void SelectingSignalInNormalModeDoesNotReplaceTreeItemsSource()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        controller.LoadDatabase(
            "sample.dbc",
            new DbcParseResult(
                FollowDatabase(),
                Array.Empty<DbcParseDiagnostic>()));
        InvokePrivate(window, "RefreshSignalTree");
        var tree = GetField<TreeView>(window, "SignalTree");
        var itemsSourceBeforeSelection = tree.ItemsSource;

        controller.Messages[0].Signals[0].IsSelected = true;
        InvokePrivate(
            window,
            "SignalSelection_Changed",
            new CheckBox(),
            new RoutedEventArgs());

        Assert.That(tree.ItemsSource, Is.SameAs(itemsSourceBeforeSelection));
    }

    [Test]
    public void MainWindowExposesDragImportOverlayAndSharedImportEntry()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(window.AllowDrop, Is.True);
            Assert.That(GetField<Border>(window, "DragImportOverlay"), Is.Not.Null);
            Assert.That(
                GetField<Border>(window, "DragImportOverlay").Visibility,
                Is.EqualTo(Visibility.Collapsed));
            Assert.That(GetField<TextBlock>(window, "DragImportStatusText"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(window, "DragImportFileListText"), Is.Not.Null);
            Assert.That(
                typeof(AnalysisWorkspaceControl).GetMethod(
                    "ImportFilesAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Not.Null);
        });
    }

    [Test]
    public void MainWindowShowsCsvTemplateMatchStatusActions()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<TextBlock>(window, "CsvMatchStatusText"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ValidateCsvTemplateButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "CancelCsvTemplateValidationButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ChangeCsvTemplateButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "EditCsvTemplateButton"), Is.Not.Null);
        });
    }

    [Test]
    public void MainWindowShowsOnlineDeviceEntryBadgeAndDetailedHealthStatus()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Button>(window, "OnlineCanButton"), Is.Not.Null);
            Assert.That(GetField<Border>(window, "OnlineCanStateBadge"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(window, "OnlineCanStateBadgeText"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(window, "OnlineCanHealthText"), Is.Not.Null);
        });
    }

    [Test]
    public void LegacyFileFollowControlsRemainAvailableToRetainedCode()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Button>(window, "StartFollowButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "PauseFollowButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ResumeFollowButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "StopFollowButton"), Is.Not.Null);
            Assert.That(GetField<ComboBox>(window, "FollowPollIntervalBox"), Is.Not.Null);
            Assert.That(GetField<ComboBox>(window, "FollowWindowBox"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ResumeFollowLatestButton"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(window, "FollowStatusText"), Is.Not.Null);
        });
    }

    [Test]
    public void Follow_controls_are_disabled_until_prerequisites_are_met()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Button>(window, "StartFollowButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "PauseFollowButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "ResumeFollowButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "StopFollowButton").IsEnabled, Is.False);
        });
    }

    [Test]
    public void LegacyFollowBadgeAndDetailKeepTheirInitialTextForRetainedCode()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Border>(window, "FollowStateBadge"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(window, "FollowStateBadgeText").Text, Is.EqualTo("未跟随"));
            Assert.That(GetField<TextBlock>(window, "FollowStatusText").Text, Is.EqualTo("实时跟随：未启动"));
        });
    }

    [Test]
    public void Resume_follow_latest_is_disabled_until_user_changes_viewport()
    {
        var window = new MainWindow();
        var resumeButton = GetField<Button>(window, "ResumeFollowLatestButton");

        SetField(window, "_isFollowing", true);
        InvokePrivate(window, "RefreshFollowAvailability");
        var enabledBeforeUserViewportChange = resumeButton.IsEnabled;

        InvokePrivate(
            window,
            "ChartWorkspace_UserViewportChanged",
            GetField<ChartWorkspaceControl>(window, "ChartWorkspace"),
            EventArgs.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(enabledBeforeUserViewportChange, Is.False);
            Assert.That(resumeButton.IsEnabled, Is.True);
        });
    }

    [Test]
    public void Chart_workspace_exposes_source_update_that_preserves_viewport()
    {
        Assert.That(
            typeof(ChartWorkspaceControl).GetMethod(
                "UpdateSourcesPreservingViewport",
                BindingFlags.Instance | BindingFlags.Public),
            Is.Not.Null);
    }

    [Test]
    public void Follow_render_queue_coalesces_pending_results_until_dispatcher_is_idle()
    {
        var window = new MainWindow();
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());
        var first = FollowResult(totalLines: 1);
        var second = FollowResult(totalLines: 2);

        InvokePrivate(
            window,
            "QueueFollowRender",
            first,
            session,
            TimeSpan.FromSeconds(60),
            true);
        InvokePrivate(
            window,
            "QueueFollowRender",
            second,
            session,
            TimeSpan.FromSeconds(30),
            true);

        Assert.Multiple(() =>
        {
            Assert.That(GetValue<bool>(window, "_isFollowRenderScheduled"), Is.True);
            Assert.That(
                GetValue<ChartLogSeriesLoadResult>(window, "_pendingFollowRenderResult"),
                Is.SameAs(second));
            Assert.That(
                GetValue<TimeSpan?>(window, "_pendingFollowRenderWindow"),
                Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(GetValue<bool>(window, "_pendingFollowRenderLatestActive"), Is.True);
        });
    }

    [Test]
    public void Paused_follow_render_is_deferred_without_scheduling_dispatcher()
    {
        var window = new MainWindow();
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());
        var result = FollowResult(totalLines: 1);

        InvokePrivate(
            window,
            "QueueFollowRender",
            result,
            session,
            TimeSpan.FromSeconds(60),
            false);

        Assert.Multiple(() =>
        {
            Assert.That(GetValue<bool>(window, "_isFollowRenderScheduled"), Is.False);
            Assert.That(
                GetValue<ChartLogSeriesLoadResult>(window, "_pendingFollowRenderResult"),
                Is.Null);
            Assert.That(
                GetValue<ChartLogSeriesLoadResult>(window, "_deferredFollowRenderResult"),
                Is.SameAs(result));
        });
    }

    [Test]
    public void User_viewport_change_defers_pending_follow_render()
    {
        var window = new MainWindow();
        var controller = new LogFollowController(_ =>
            Task.FromResult(new LogTailReadResult(Array.Empty<string>(), 0)));
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());
        var result = FollowResult(totalLines: 1);

        SetField(window, "_isFollowing", true);
        SetField(window, "_followController", controller);
        InvokePrivate(
            window,
            "QueueFollowRender",
            result,
            session,
            TimeSpan.FromSeconds(60),
            true);
        InvokePrivate(
            window,
            "ChartWorkspace_UserViewportChanged",
            GetField<ChartWorkspaceControl>(window, "ChartWorkspace"),
            EventArgs.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(GetValue<bool>(window, "_isFollowLatestActive"), Is.False);
            Assert.That(
                GetValue<ChartLogSeriesLoadResult>(window, "_pendingFollowRenderResult"),
                Is.Null);
            Assert.That(
                GetValue<ChartLogSeriesLoadResult>(window, "_deferredFollowRenderResult"),
                Is.SameAs(result));
            Assert.That(controller.Status, Is.Not.EqualTo(LogFollowStatus.Paused));
            Assert.That(GetField<Button>(window, "PauseFollowButton").IsEnabled, Is.True);
            Assert.That(GetField<Button>(window, "ResumeFollowButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "ResumeFollowLatestButton").IsEnabled, Is.True);
        });
    }

    [Test]
    public void Follow_startup_result_is_stale_after_session_changes()
    {
        var window = new MainWindow();
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());

        SetField(window, "_isFollowing", true);
        SetField(window, "_liveSession", session);
        SetField(window, "_followSessionRevision", 3L);

        Assert.Multiple(() =>
        {
            Assert.That(
                (bool)InvokePrivate(window, "IsCurrentFollowSession", 3L, session)!,
                Is.True);
            Assert.That(
                (bool)InvokePrivate(window, "IsCurrentFollowSession", 2L, session)!,
                Is.False);
        });

        InvokePrivate(window, "StopFollowSession", false);

        Assert.That(
            (bool)InvokePrivate(window, "IsCurrentFollowSession", 3L, session)!,
            Is.False);
    }

    [Test]
    public void Follow_rendering_is_frozen_during_png_export_scope()
    {
        var window = new MainWindow();
        var timer = new DispatcherTimer();
        timer.Start();
        SetField(window, "_followTimer", timer);

        var freeze = (IDisposable)InvokePrivate(
            window,
            "SuspendFollowRenderingForExport")!;

        Assert.Multiple(() =>
        {
            Assert.That(GetValue<bool>(window, "_isFollowRenderFrozen"), Is.True);
            Assert.That(timer.IsEnabled, Is.False);
        });

        freeze.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(GetValue<bool>(window, "_isFollowRenderFrozen"), Is.False);
            Assert.That(timer.IsEnabled, Is.True);
        });
    }

    [Test]
    public void Follow_disables_workspace_changing_actions()
    {
        var window = new MainWindow();
        SetField(window, "_isFollowing", true);

        InvokePrivate(window, "RefreshFollowAvailability");
        InvokePrivate(
            window,
            "RefreshCsvMatchStatus",
            CsvTemplateMatchResult.NotValidated);

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Border>(window, "SignalPanelContent").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "ValidateCsvTemplateButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "ChangeCsvTemplateButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "EditCsvTemplateButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "CsvTemplateButton").IsEnabled, Is.False);
        });
    }

    [Test]
    public void Truncated_follow_read_stops_following_and_shows_restart_message()
    {
        var window = new MainWindow();
        var controller = new LogFollowController(_ =>
            Task.FromResult(new LogTailReadResult(Array.Empty<string>(), 0)));
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());

        SetField(window, "_isFollowing", true);
        SetField(window, "_isFollowLatestActive", true);
        SetField(window, "_followController", controller);
        SetField(window, "_liveSession", session);

        InvokePrivate(window, "HandleTruncatedFollowRead", "日志文件可能已被替换或覆盖，需要重新开始跟随。");

        Assert.Multiple(() =>
        {
            Assert.That(GetValue<bool>(window, "_isFollowing"), Is.False);
            Assert.That(GetField<Button>(window, "StopFollowButton").IsEnabled, Is.False);
            Assert.That(GetField<TextBlock>(window, "FollowStatusText").Text, Does.Contain("重新开始"));
            Assert.That(GetField<TextBlock>(window, "FollowStateBadgeText").Text, Is.EqualTo("未跟随"));
        });
    }

    [Test]
    public void Resume_follow_restarts_latest_window_after_manual_pause()
    {
        var window = new MainWindow();
        var controller = new LogFollowController(_ =>
            Task.FromResult(new LogTailReadResult(Array.Empty<string>(), 0)));
        controller.Pause();
        var session = new LiveChartLogSeriesSession(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new LogParseRequest("sample.asc"),
            Array.Empty<SelectedSignal>());
        var result = FollowResult(totalLines: 1);

        SetField(window, "_isFollowing", true);
        SetField(window, "_isFollowLatestActive", false);
        SetField(window, "_followController", controller);
        SetField(window, "_liveSession", session);
        SetField(window, "_deferredFollowRenderResult", result);
        SetField(window, "_deferredFollowRenderSession", session);

        InvokePrivate(window, "ResumeFollow_Click", window, new RoutedEventArgs());

        Assert.Multiple(() =>
        {
            Assert.That(controller.Status, Is.EqualTo(LogFollowStatus.Following));
            Assert.That(GetValue<bool>(window, "_isFollowLatestActive"), Is.True);
        });
    }

    [Test]
    public void CsvTemplateMatchFailureUsesRedStatusText()
    {
        var window = new MainWindow();
        var statusText = GetField<TextBlock>(window, "CsvMatchStatusText");

        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "RefreshCsvMatchStatus",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(
                window.AnalysisWorkspace,
                new object[]
                {
                    CsvTemplateMatchResult.Failed(
                        100,
                        80,
                        20,
                        new[]
                        {
                            new CsvTemplateMatchIssue("CAN ID", "无效", 20)
                        })
                });

        var brush = (SolidColorBrush)statusText.Foreground;
        Assert.That(brush.Color, Is.EqualTo(Color.FromRgb(220, 38, 38)));
    }

    [Test]
    public void DragImportFileListShowsFileTypeAndName()
    {
        var result = WorkspaceImportPreflight.Analyze(new[]
        {
            WriteTempFile("sample.dbc"),
            WriteTempFile("sample.csv")
        });

        var text = (string)typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "FormatDragImportFileList",
                BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { result })!;

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("DBC"));
            Assert.That(text, Does.Contain("日志"));
            Assert.That(text, Does.Contain("sample.dbc"));
            Assert.That(text, Does.Contain("sample.csv"));
        });
    }

    [Test]
    public void CsvTemplateActionsAreDisabledForAscLog()
    {
        var window = new MainWindow();
        var controller = (MainWorkspaceController)typeof(AnalysisWorkspaceControl)
            .GetField(
                "_controller",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window.AnalysisWorkspace)!;
        controller.SetLog("sample.asc", null, null);

        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "RefreshCsvMatchStatus",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window.AnalysisWorkspace, new object[] { controller.CsvTemplateMatch });

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Button>(window, "ValidateCsvTemplateButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "CancelCsvTemplateValidationButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "ChangeCsvTemplateButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "EditCsvTemplateButton").IsEnabled, Is.False);
            Assert.That(GetField<Button>(window, "CsvTemplateButton").IsEnabled, Is.True);
        });
    }

    [Test]
    public void ChartDisplayModeControlsAreOwnedOnlyByChartWorkspace()
    {
        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(
                typeof(AnalysisWorkspaceControl).GetField(
                    "OverlayModeButton",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                Is.Null);
            Assert.That(
                typeof(AnalysisWorkspaceControl).GetField(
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

    [Test]
    public void MainWindowDefaultsLargerThanCsvTemplateEditor()
    {
        var mainWindow = new MainWindow();
        var editor = new CsvTemplateEditorWindow();

        Assert.Multiple(() =>
        {
            Assert.That(mainWindow.Width, Is.GreaterThan(editor.Width));
            Assert.That(mainWindow.Height, Is.GreaterThan(editor.Height));
            Assert.That(
                mainWindow.WindowStartupLocation,
                Is.EqualTo(WindowStartupLocation.CenterScreen));
        });
    }

    [Test]
    public void BottomCsvTemplateEditorLoadsAutomaticallyMatchedTemplate()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        controller.SetLog("sample.csv", null, null);
        var revision = controller.WorkspaceRevision;
        controller.BeginCsvTemplateDiscovery();
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "Automatically matched"
        };
        var candidate = new CsvTemplateCandidateResult(
            "auto.cantemplate",
            template.Name,
            template,
            true,
            CsvTemplateMatchResult.Passed(
                10,
                10,
                Array.Empty<CsvTemplateMatchIssue>()),
            null);
        controller.ApplyCsvTemplateDiscoveryResult(
            new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.Matched,
                candidate,
                Array.Empty<CsvTemplateCandidateResult>(),
                [candidate]),
            revision);

        var editor = CreateCsvTemplateEditor(window, useCurrentTemplate: true);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetField<TextBox>(editor, "TemplateNameTextBox").Text,
                Is.EqualTo(template.Name));
            Assert.That(
                GetValue<string?>(editor, "_currentTemplatePath"),
                Is.EqualTo(candidate.TemplatePath));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void LegacyFileFollowRemainsHiddenAfterStateAndLanguageRefresh(bool following)
    {
        var window = new MainWindow();
        try
        {
            SetField(window, "_isFollowing", following);
            InvokePrivate(window, "RefreshFollowAvailability");
            InvokePrivate(window, "RefreshLocalizedText");
            window.Measure(new Size(1400, 800));
            window.Arrange(new Rect(0, 0, 1400, 800));
            var panel = GetField<StackPanel>(window, "LegacyFileFollowPanel");
            Assert.Multiple(() =>
            {
                Assert.That(panel.Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(panel.ActualWidth, Is.Zero, "Hidden legacy controls must not consume toolbar space.");
                Assert.That(GetField<Button>(window, "StartFollowButton").IsVisible, Is.False);
                Assert.That(GetField<StackPanel>(window, "FollowActivePanel").IsVisible, Is.False);
                Assert.That(GetField<Border>(window, "FollowCompactStateBadge").IsVisible, Is.False);
                Assert.That(GetField<TextBlock>(window, "FollowStatusText").Visibility,
                    Is.EqualTo(Visibility.Collapsed));
                Assert.That(GetField<Button>(window, "OnlineCanButton").Visibility,
                    Is.EqualTo(Visibility.Visible));
                Assert.That(GetField<Button>(window, "OnlineChartButton").Visibility,
                    Is.EqualTo(Visibility.Visible));
                Assert.That(GetField<Button>(window, "OpenLogButton").Visibility,
                    Is.EqualTo(Visibility.Visible));
            });
        }
        finally { window.Close(); }
    }

    [Test]
    public void MainWindowResolvesBoundsFromItsCurrentMonitor()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "MainWindow.xaml.cs"));

        Assert.That(source, Does.Contain("WindowMonitorWorkArea.GetForWindow"));
    }

    [Test]
    public void MaximizingMainWindowReleasesNormalWorkAreaSizeLimits()
    {
        var window = new MainWindow
        {
            MaxWidth = 1280,
            MaxHeight = 720,
            WindowState = WindowState.Maximized
        };

        InvokePrivate(window, "MainWindow_StateChanged", window, EventArgs.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(window.MaxWidth, Is.EqualTo(double.PositiveInfinity));
            Assert.That(window.MaxHeight, Is.EqualTo(double.PositiveInfinity));
        });
    }

    [Test]
    public void BottomCsvTemplateEditorUsesTheMatchedCsvForPreview()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        controller.SetLog("matched-log.csv", null, null);
        var revision = controller.WorkspaceRevision;
        controller.BeginCsvTemplateDiscovery();
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "Automatically matched"
        };
        var candidate = new CsvTemplateCandidateResult(
            "auto.cantemplate",
            template.Name,
            template,
            true,
            CsvTemplateMatchResult.Passed(
                10,
                10,
                Array.Empty<CsvTemplateMatchIssue>()),
            null);
        controller.ApplyCsvTemplateDiscoveryResult(
            new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.Matched,
                candidate,
                Array.Empty<CsvTemplateCandidateResult>(),
                [candidate]),
            revision);

        var editor = CreateCsvTemplateEditor(window, useCurrentTemplate: true);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetField<TextBlock>(editor, "CsvPathText").Text,
                Is.EqualTo("matched-log.csv"));
            Assert.That(
                GetValue<string?>(editor, "_csvPath"),
                Is.EqualTo("matched-log.csv"));
        });
    }

    [Test]
    public void BottomCsvTemplateEditorLoadsManuallySelectedTemplate()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        controller.SetLog("sample.csv", null, null);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "Manually selected"
        };
        controller.ApplyManualCsvTemplate(template, "manual.cantemplate");

        var editor = CreateCsvTemplateEditor(window, useCurrentTemplate: true);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetField<TextBox>(editor, "TemplateNameTextBox").Text,
                Is.EqualTo(template.Name));
            Assert.That(
                GetValue<string?>(editor, "_currentTemplatePath"),
                Is.EqualTo("manual.cantemplate"));
        });
    }

    [Test]
    public void ToolbarCsvTemplateEditorKeepsBuiltInTemplateDefault()
    {
        var window = new MainWindow();
        var controller = GetValue<MainWorkspaceController>(window, "_controller");
        controller.SetLog("sample.csv", null, null);
        controller.ApplyManualCsvTemplate(
            CsvTemplate.CreateCurrentSampleTemplate() with
            {
                Name = "Current workspace template"
            },
            "current.cantemplate");

        var editor = CreateCsvTemplateEditor(window, useCurrentTemplate: false);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetField<TextBox>(editor, "TemplateNameTextBox").Text,
                Is.EqualTo(CsvTemplate.CreateCurrentSampleTemplate().Name));
            Assert.That(
                GetValue<string?>(editor, "_currentTemplatePath"),
                Is.Null);
        });
    }

    [Test]
    public void BottomCsvTemplateEditorWithoutCurrentTemplateUsesBuiltInDefault()
    {
        var window = new MainWindow();

        var editor = CreateCsvTemplateEditor(window, useCurrentTemplate: true);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetField<TextBox>(editor, "TemplateNameTextBox").Text,
                Is.EqualTo(CsvTemplate.CreateCurrentSampleTemplate().Name));
            Assert.That(
                GetValue<string?>(editor, "_currentTemplatePath"),
                Is.Null);
        });
    }

    [Test]
    public void CsvTemplateEditorShowsOnlyRelevantTimestampOptions()
    {
        var window = new CsvTemplateEditorWindow();
        var relative = GetField<RadioButton>(window, "RelativeTimeRadioButton");
        var dateTime = GetField<RadioButton>(window, "DateTimeRadioButton");
        var trailing = GetField<RadioButton>(window, "TrailingTimeRadioButton");
        var custom = GetField<RadioButton>(window, "CustomTimestampFormatRadioButton");
        var numericPanel = GetField<FrameworkElement>(window, "NumericTimeOptionsPanel");
        var textPanel = GetField<FrameworkElement>(window, "TimestampPatternCard");
        var fixedPanel = GetField<FrameworkElement>(window, "FixedTimeOptionsPanel");
        var intervalMode = GetField<FrameworkElement>(window, "TimestampIntervalCheckBox");

        trailing.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(intervalMode.Visibility, Is.EqualTo(Visibility.Collapsed));
        });

        relative.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(intervalMode.Visibility, Is.EqualTo(Visibility.Visible));
        });

        dateTime.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Visible));
        });

        custom.IsChecked = true;
        GetField<TextBox>(window, "TimestampPatternTextBox").Text = "SSS.fff.uuu";
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(intervalMode.Visibility, Is.EqualTo(Visibility.Visible));
        });
    }

    [Test]
    public void CsvTemplateEditorKeepsTimestampPatternSeparateFromTimeTypeCard()
    {
        var window = new CsvTemplateEditorWindow();
        var typeCard = GetField<Border>(window, "TimestampTypeCard");
        var patternCard = GetField<Border>(window, "TimestampPatternCard");
        var patternTextBox = GetField<TextBox>(window, "TimestampPatternTextBox");
        var custom = GetField<RadioButton>(window, "CustomTimestampFormatRadioButton");

        Assert.Multiple(() =>
        {
            Assert.That(patternCard.Parent, Is.SameAs(typeCard.Parent));
            Assert.That(typeCard.IsAncestorOf(patternCard), Is.False);
            Assert.That(patternCard.IsAncestorOf(patternTextBox), Is.True);
            Assert.That(typeCard.IsAncestorOf(custom), Is.True);
        });
    }

    [Test]
    public void CsvTemplateEditorLoadsPatternedTemplateAsExactTimestampType()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            TimestampFormat = CsvTimestampFormat.DateTimeText,
            TimestampPattern = "yyyy/MM/dd HH:mm:ss.fff"
        };
        var window = new CsvTemplateEditorWindow(initialTemplate: template);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetField<RadioButton>(window, "CustomTimestampFormatRadioButton").IsChecked,
                Is.True);
            Assert.That(
                GetField<FrameworkElement>(window, "TimestampPatternCard").Visibility,
                Is.EqualTo(Visibility.Visible));
            Assert.That(
                GetField<TextBox>(window, "TimestampPatternTextBox").Text,
                Is.EqualTo(template.TimestampPattern));
        });
    }

    [Test]
    public void CsvTemplateEditorSwitchesDataMappingPanelsAndUsesRoundedCards()
    {
        var window = new CsvTemplateEditorWindow();
        var single = GetField<RadioButton>(window, "SingleDataFormatRadioButton");
        var multiple = GetField<RadioButton>(window, "MultipleDataFormatRadioButton");
        var singlePanel = GetField<FrameworkElement>(window, "SingleDataMappingPanel");
        var byteOrderPanel = GetField<FrameworkElement>(window, "SingleDataOrderPanel");
        var multiplePanel = GetField<FrameworkElement>(window, "MultipleDataMappingPanel");

        single.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(singlePanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(byteOrderPanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(multiplePanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(window.Resources["EditorSectionCardStyle"], Is.TypeOf<Style>());
        });

        multiple.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(singlePanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(byteOrderPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(multiplePanel.Visibility, Is.EqualTo(Visibility.Visible));
        });
    }

    [Test]
    public void CsvTemplateEditorPrimaryButtonsKeepReadableHoverContrast()
    {
        var window = new CsvTemplateEditorWindow();
        var primaryStyle = window.Resources["PrimaryActionButtonStyle"] as Style;
        Assert.That(primaryStyle, Is.Not.Null);

        var saveButton = window.FindName("SaveTemplateButton") as Button;
        var testButton = window.FindName("StartPreviewTestButton") as Button;
        Assert.That(saveButton, Is.Not.Null);
        Assert.That(testButton, Is.Not.Null);

        var template = (ControlTemplate)primaryStyle!.Setters
            .Cast<Setter>()
            .Single(setter => setter.Property == Control.TemplateProperty)
            .Value;
        var hoverTrigger = template.Triggers
            .OfType<Trigger>()
            .Single(trigger =>
                trigger.Property == UIElement.IsMouseOverProperty &&
                Equals(trigger.Value, true));
        var hoverBackground = (SolidColorBrush)hoverTrigger.Setters
            .Cast<Setter>()
            .Single(setter => setter.Property == Control.BackgroundProperty)
            .Value;
        var hoverForeground = (SolidColorBrush)hoverTrigger.Setters
            .Cast<Setter>()
            .Single(setter => setter.Property == Control.ForegroundProperty)
            .Value;

        Assert.Multiple(() =>
        {
            Assert.That(saveButton!.Style, Is.SameAs(primaryStyle));
            Assert.That(testButton!.Style, Is.SameAs(primaryStyle));
            Assert.That(hoverBackground.Color, Is.EqualTo(Color.FromRgb(0x1D, 0x4E, 0xD8)));
            Assert.That(hoverForeground.Color, Is.EqualTo(Colors.White));
        });
    }

    [Test]
    public void CsvTemplateEditorProvidesTimestampFormatHelpWindow()
    {
        var editor = new CsvTemplateEditorWindow();
        var helpButton = GetField<Button>(editor, "TimestampFormatHelpButton");
        var help = new CsvTimestampFormatHelpWindow();

        Assert.Multiple(() =>
        {
            Assert.That(helpButton.Content?.ToString(), Is.Not.Empty);
            Assert.That(help.WindowStartupLocation, Is.EqualTo(WindowStartupLocation.CenterOwner));
            Assert.That(
                ((TextBlock)help.FindName("YearTokenText")).Text,
                Is.EqualTo("yyyy"));
            Assert.That(
                ((TextBlock)help.FindName("FullDatePatternText")).Text,
                Is.EqualTo("yyyy/MM/dd HH:mm:ss.fff.uuu"));
        });
    }

    [Test]
    public void CsvTemplateEditorSavesOnlyOptionsRelevantToSelectedModes()
    {
        var window = new CsvTemplateEditorWindow();
        GetField<RadioButton>(window, "CustomTimestampFormatRadioButton").IsChecked = true;
        GetField<TextBox>(window, "TimestampPatternTextBox").Text = "SSS.fff.uuu";
        GetField<CheckBox>(window, "TimestampIntervalCheckBox").IsChecked = true;
        GetField<RadioButton>(window, "SingleDataFormatRadioButton").IsChecked = true;
        GetField<TextBox>(window, "DataColumnTextBox").Text = "20";
        GetField<TextBox>(window, "Data0ColumnTextBox").Text = "21";
        GetField<ComboBox>(window, "DataByteOrderComboBox").SelectedValue =
            CsvDataByteOrder.ReverseWholeFrame;

        var singleTemplate = (CsvTemplate)typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "CreateTemplateFromEditor",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

        GetField<TextBox>(window, "TimestampPatternTextBox").Text =
            "yyyy/MM/dd HH:mm:ss.fff";
        GetField<TextBox>(window, "TimestampSampleTextBox").Text =
            "2026/07/03 09:10:11.123";
        GetField<RadioButton>(window, "MultipleDataFormatRadioButton").IsChecked = true;
        for (var index = 0; index < 8; index++)
        {
            GetField<TextBox>(window, $"Data{index}ColumnTextBox").Text =
                (index + 20).ToString();
        }

        var multipleTemplate = (CsvTemplate)typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "CreateTemplateFromEditor",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

        Assert.Multiple(() =>
        {
            Assert.That(singleTemplate.TimestampFormat, Is.EqualTo(CsvTimestampFormat.RelativeNumber));
            Assert.That(singleTemplate.TimestampPattern, Is.EqualTo("SSS.fff.uuu"));
            Assert.That(singleTemplate.TimestampValueMode, Is.EqualTo(CsvTimestampValueMode.Interval));
            Assert.That(singleTemplate.Columns.Data, Is.EqualTo(20));
            Assert.That(singleTemplate.Columns.DataColumns, Is.Empty);
            Assert.That(
                singleTemplate.DataByteOrder,
                Is.EqualTo(CsvDataByteOrder.ReverseWholeFrame));
            Assert.That(multipleTemplate.TimestampFormat, Is.EqualTo(CsvTimestampFormat.DateTimeText));
            Assert.That(
                multipleTemplate.TimestampPattern,
                Is.EqualTo("yyyy/MM/dd HH:mm:ss.fff"));
            Assert.That(multipleTemplate.Columns.Data, Is.Null);
            Assert.That(multipleTemplate.DataByteOrder, Is.EqualTo(CsvDataByteOrder.AsWritten));
            Assert.That(
                multipleTemplate.Columns.DataColumns,
                Is.EqualTo(Enumerable.Range(20, 8)));
        });
    }

    [Test]
    public void CsvTemplateEditorValidatesTimestampSampleAndSavesFrameAliases()
    {
        var window = new CsvTemplateEditorWindow();
        GetField<RadioButton>(window, "CustomTimestampFormatRadioButton").IsChecked = true;
        var pattern = GetField<TextBox>(window, "TimestampPatternTextBox");
        var sample = GetField<TextBox>(window, "TimestampSampleTextBox");
        var validation = GetField<TextBlock>(window, "TimestampValidationText");

        pattern.Text = "'['yyyy-MM-dd HH:mm:ss.fff']'";
        sample.Text = "[2026-07-03 09:10:11.123]";

        GetField<TextBox>(window, "StandardFrameAliasesTextBox").Text =
            "standard, std";
        GetField<TextBox>(window, "ExtendedFrameAliasesTextBox").Text =
            "extended, extend, ext";
        GetField<TextBox>(window, "DataFrameAliasesTextBox").Text =
            "data";
        GetField<TextBox>(window, "RemoteFrameAliasesTextBox").Text =
            "remote, rtr";
        GetField<TextBox>(window, "ErrorFrameAliasesTextBox").Text =
            "error";

        var template = (CsvTemplate)typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "CreateTemplateFromEditor",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

        Assert.Multiple(() =>
        {
            Assert.That(validation.Text, Is.EqualTo(LocalizationRuntime.GetStringOrFallback(
                "CsvEditor.TimestampValidation.Valid", "样例验证通过。")));
            Assert.That(template.TimestampPattern, Is.EqualTo(pattern.Text));
            Assert.That(
                template.EffectiveFrameTextMappings.ExtendedFrameAliases,
                Is.EqualTo(new[] { "extended", "extend", "ext" }));
            Assert.That(
                template.EffectiveFrameTextMappings.RemoteFrameAliases,
                Is.EqualTo(new[] { "remote", "rtr" }));
        });
    }

    [Test]
    public void CsvTemplateEditorNewStartsBlankAndRequiresExplicitNumericTimeUnit()
    {
        var window = new CsvTemplateEditorWindow();
        var newTemplate = typeof(CsvTemplateEditorWindow).GetMethod(
            "NewTemplate_Click",
            BindingFlags.Instance | BindingFlags.NonPublic);

        newTemplate!.Invoke(window, [null, new RoutedEventArgs()]);

        Assert.Multiple(() =>
        {
            Assert.That(GetField<TextBox>(window, "TimestampColumnTextBox").Text, Is.Empty);
            Assert.That(GetField<TextBox>(window, "CanIdColumnTextBox").Text, Is.Empty);
            Assert.That(GetField<TextBox>(window, "DlcColumnTextBox").Text, Is.Empty);
            Assert.That(GetField<TextBox>(window, "DataColumnTextBox").Text, Is.Empty);
            Assert.That(GetField<TextBox>(window, "FrameFormatColumnTextBox").Text, Is.Empty);
            Assert.That(GetField<TextBox>(window, "FrameKindColumnTextBox").Text, Is.Empty);
            Assert.That(GetField<ComboBox>(window, "TimeUnitComboBox").SelectedIndex, Is.EqualTo(-1));
        });

        GetField<TextBox>(window, "TimestampColumnTextBox").Text = "1";
        GetField<TextBox>(window, "CanIdColumnTextBox").Text = "2";
        GetField<TextBox>(window, "DlcColumnTextBox").Text = "3";
        GetField<TextBox>(window, "DataColumnTextBox").Text = "4";
        var createTemplate = typeof(CsvTemplateEditorWindow).GetMethod(
            "CreateTemplateFromEditor",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var missingUnit = Assert.Throws<TargetInvocationException>(() =>
            createTemplate.Invoke(window, null));
        Assert.That(
            missingUnit!.InnerException,
            Is.TypeOf<CsvTemplateValidationException>());
        GetField<ComboBox>(window, "TimeUnitComboBox").SelectedValue =
            CsvTimeUnit.Milliseconds;

        var template = (CsvTemplate)createTemplate.Invoke(window, null)!;

        Assert.Multiple(() =>
        {
            Assert.That(template.TimeUnit, Is.EqualTo(CsvTimeUnit.Milliseconds));
            Assert.That(template.Columns.FrameFormat, Is.Null);
            Assert.That(template.Columns.FrameKind, Is.Null);
        });
    }

    [Test]
    public void CsvTemplateEditorNewSuggestsNumericTimeUnitFromMappedHeader()
    {
        var csv = WriteTempFile("time-ms.csv");
        File.WriteAllText(
            csv,
            "Time(ms),ID,DLC,Data" + Environment.NewLine +
            "36.1,123,1,11");
        var window = new CsvTemplateEditorWindow();
        typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "NewTemplate_Click",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [null, new RoutedEventArgs()]);
        GetField<TextBox>(window, "TimestampColumnTextBox").Text = "1";

        var selected = (bool)typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "TrySelectPreviewCsv",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [new[] { csv }, false])!;

        Assert.Multiple(() =>
        {
            Assert.That(selected, Is.True);
            Assert.That(
                GetField<ComboBox>(window, "TimeUnitComboBox").SelectedValue,
                Is.EqualTo(CsvTimeUnit.Milliseconds));
        });
    }

    [Test]
    public void CsvTemplateEditorAcceptsOneCsvPreviewSampleAndRejectsOtherDrops()
    {
        var window = new CsvTemplateEditorWindow();
        var csv = WriteTempFile("preview.csv");
        var text = WriteTempFile("preview.txt");
        var method = typeof(CsvTemplateEditorWindow).GetMethod(
            "TrySelectPreviewCsv",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.That(method, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(
                method!.Invoke(window, [new[] { csv }, false]),
                Is.EqualTo(true));
            Assert.That(GetValue<string?>(window, "_csvPath"), Is.EqualTo(csv));
            Assert.That(
                method.Invoke(window, [new[] { csv, text }, false]),
                Is.EqualTo(false));
            Assert.That(
                method.Invoke(window, [new[] { text }, false]),
                Is.EqualTo(false));
        });
    }

    [Test]
    public void CsvTemplateEditorExposesAnIndependentCsvDropTarget()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "CsvTemplates",
            "CsvTemplateEditorWindow.xaml"));
        var namedElements = document.Descendants()
            .Where(element => element.Attribute(x + "Name") is not null)
            .ToDictionary(element => (string)element.Attribute(x + "Name")!);

        Assert.Multiple(() =>
        {
            Assert.That((string?)document.Root?.Attribute("AllowDrop"), Is.EqualTo("True"));
            Assert.That((string?)document.Root?.Attribute("Drop"), Is.EqualTo("CsvEditor_Drop"));
            Assert.That(namedElements, Does.ContainKey("CsvDropOverlay"));
            Assert.That(namedElements, Does.ContainKey("CsvDropStatusText"));
        });
    }

    [Test]
    public void CsvTemplateEditorAllowsTestingAnExactPatternWithoutAnOptionalSample()
    {
        var window = new CsvTemplateEditorWindow();
        GetField<RadioButton>(window, "CustomTimestampFormatRadioButton").IsChecked = true;
        GetField<TextBox>(window, "TimestampPatternTextBox").Text =
            "'['yyyy-MM-dd HH:mm:ss.fff']'";
        GetField<TextBox>(window, "TimestampSampleTextBox").Text = string.Empty;

        var result = (CsvTemplate)typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "CreateTemplateFromEditor",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

        Assert.Multiple(() =>
        {
            Assert.That(result.TimestampPattern, Is.EqualTo("'['yyyy-MM-dd HH:mm:ss.fff']'"));
            Assert.That(
                GetField<TextBlock>(window, "TimestampValidationText").Text,
                Is.EqualTo(LocalizationRuntime.GetStringOrFallback(
                    "CsvEditor.TimestampValidation.SampleOptional", "精确格式已启用；实际时间样例为可选，填写后才会校验。")));
        });
    }

    [Test]
    public void CsvTemplateEditorShowsInvalidTimestampSampleImmediately()
    {
        var window = new CsvTemplateEditorWindow();
        GetField<RadioButton>(window, "CustomTimestampFormatRadioButton").IsChecked = true;
        GetField<TextBox>(window, "TimestampPatternTextBox").Text =
            "HH:mm:ss.fff";
        GetField<TextBox>(window, "TimestampSampleTextBox").Text =
            "not-a-time";

        Assert.That(
            GetField<TextBlock>(window, "TimestampValidationText").Text,
            Is.EqualTo(LocalizationRuntime.GetStringOrFallback(
                "CsvEditor.TimestampValidation.Invalid", "样例与格式不匹配。")));
    }

    [Test]
    public void CsvTemplateCandidateSelectionShowsRankedMatchDetails()
    {
        var match = CsvTemplateMatchResult.Passed(
            candidateRows: 1000,
            successfulRows: 990,
            Array.Empty<CsvTemplateMatchIssue>());
        var candidate = new CsvTemplateCandidateResult(
            @"D:\Templates\sample.cantemplate",
            "Sample",
            CsvTemplate.CreateCurrentSampleTemplate(),
            true,
            match,
            null);
        var window = new CsvTemplateCandidateSelectionWindow([candidate]);
        var list = (ListView)window.FindName("CandidateList");

        list.SelectedIndex = 0;
        var columns = ((GridView)list.View).Columns;

        Assert.Multiple(() =>
        {
            Assert.That(list.Items.Count, Is.EqualTo(1));
            Assert.That(((Button)window.FindName("ConfirmButton")).IsEnabled, Is.True);
            Assert.That(columns.Count, Is.EqualTo(4));
            Assert.That(columns[2].Width, Is.GreaterThan(0));
            Assert.That(columns[3].Width, Is.GreaterThan(0));
        });
    }

    [Test]
    public void MainWindowExposesCompleteCsvTemplateMatchDetails()
    {
        var mainWindow = new MainWindow();
        var detailsButton = GetField<Button>(
            mainWindow,
            "CsvTemplateMatchDetailsButton");
        var candidates = new[]
        {
            new CsvTemplateCandidateResult(
                @"D:\Templates\broken.cantemplate",
                "broken",
                null,
                false,
                null,
                "CSV 模板 JSON 格式无效。",
                CsvTemplateCandidateFailureKind.InvalidTemplate),
            new CsvTemplateCandidateResult(
                @"D:\Templates\columns.cantemplate",
                "columns",
                CsvTemplate.CreateCurrentSampleTemplate(),
                false,
                null,
                "CSV 数据行只有 4 列，模板需要第 21 列。",
                CsvTemplateCandidateFailureKind.StructureMismatch)
        };
        var detailsWindow = new CsvTemplateMatchDetailsWindow(candidates);
        var list = (ListView)detailsWindow.FindName("CandidateDetailsList");

        Assert.Multiple(() =>
        {
            Assert.That(detailsButton, Is.Not.Null);
            Assert.That(list.Items.Count, Is.EqualTo(2));
            Assert.That(((GridView)list.View).Columns.Count, Is.GreaterThanOrEqualTo(5));
        });
    }

    [Test]
    public void CsvTemplateMatchDetailsShowsUnknownRawFrameDescription()
    {
        var match = CsvTemplateMatchResult.Failed(
            candidateRows: 10,
            successfulRows: 9,
            failedRows: 1,
            new[]
            {
                new CsvTemplateMatchIssue(
                    "帧类型",
                    "无法识别帧类型。",
                    1,
                    "vendor_frame")
            });
        var candidate = new CsvTemplateCandidateResult(
            @"D:\Templates\sample.cantemplate",
            "sample",
            CsvTemplate.CreateCurrentSampleTemplate(),
            true,
            match,
            "无法识别帧类型。",
            CsvTemplateCandidateFailureKind.MatchBelowThreshold);
        var window = new CsvTemplateMatchDetailsWindow([candidate]);
        var list = (ListView)window.FindName("CandidateDetailsList");
        list.SelectedIndex = 0;
        var issues = (ListView)window.FindName("IssueDetailsList");
        var issue = issues.Items[0];

        Assert.Multiple(() =>
        {
            Assert.That(
                issue.GetType().GetProperty("FieldNameText")!.GetValue(issue),
                Is.EqualTo("帧类型"));
            Assert.That(
                issue.GetType().GetProperty("RawValueText")!.GetValue(issue),
                Is.EqualTo("vendor_frame"));
            Assert.That(
                issue.GetType().GetProperty("CountText")!.GetValue(issue),
                Is.EqualTo("1"));
            Assert.That(
                ((GridView)issues.View).Columns.Count,
                Is.EqualTo(4));
        });
    }

    [Test]
    public async Task FileButtonAndDropCsvImportsUseSameResolutionFlow()
    {
        var csv = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(
            csv,
            "time,id,dlc,data\n0,123,1,11\n");
        var fileWindow = new MainWindow();
        var dropWindow = new MainWindow();

        await (Task)InvokePrivate(
            fileWindow,
            "ImportFromFileButtonAsync",
            (object)new[] { csv })!;
        await (Task)InvokePrivate(
            dropWindow,
            "ImportFromDropAsync",
            (object)new[] { csv })!;

        var fileController = GetField<MainWorkspaceController>(
            fileWindow,
            "_controller");
        var dropController = GetField<MainWorkspaceController>(
            dropWindow,
            "_controller");
        Assert.Multiple(() =>
        {
            Assert.That(fileController.LogPath, Is.EqualTo(Path.GetFullPath(csv)));
            Assert.That(dropController.LogPath, Is.EqualTo(fileController.LogPath));
            Assert.That(
                dropController.CsvTemplateDiscovery.Status,
                Is.EqualTo(fileController.CsvTemplateDiscovery.Status));
            Assert.That(fileController.RequiresCsvTemplateMatch, Is.True);
            Assert.That(dropController.RequiresCsvTemplateMatch, Is.True);
        });

        fileWindow.Close();
        dropWindow.Close();
    }

    private static ChartSeriesSource Source()
    {
        return Source(
            new[] { 0d, 1d },
            new[] { 1d, 2d });
    }

    private static ChartSeriesSource Source(
        IReadOnlyList<double> timestamps,
        IReadOnlyList<double> values)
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
                timestamps,
                values));
    }

    private static CanDatabase FollowDatabase() =>
        new(new[]
        {
            new CanMessageDefinition(
                0x100,
                CanFrameFormat.Standard,
                "Message",
                8,
                "ECU",
                new[]
                {
                    new CanSignalDefinition(
                        "Signal",
                        0,
                        8,
                        SignalByteOrder.Intel,
                        false,
                        1,
                        0,
                        0,
                        255,
                        string.Empty,
                        Array.Empty<string>(),
                        Array.Empty<CanValueDescription>())
                })
        });

    private static SelectedSignal FollowSelectedSignal() =>
        new(
            0x100,
            CanFrameFormat.Standard,
            "Message",
            "Signal",
            string.Empty,
            "#2563EB",
            true);

    private static ChartLogSeriesLoadResult FollowResult(long totalLines) =>
        FollowResult(totalLines, Array.Empty<ChartSeriesSource>());

    private static ChartLogSeriesLoadResult FollowResult(
        long totalLines,
        IReadOnlyList<ChartSeriesSource> sources) =>
        new(
            sources,
            new LogParseSummary(
                LogParseStatus.Completed,
                totalLines,
                DataFrames: totalLines,
                ErrorLines: 0,
                IgnoredLines: 0,
                RemoteFrames: 0,
                ErrorFrames: 0,
                TimestampRegressions: 0,
                InferredFrameFormats: 0,
                IsPossiblyOutOfOrder: false),
            new SignalDecodingSummary(
                totalLines,
                unknownFrameCount: 0,
                Array.Empty<uint>(),
                decodeFailureCount: 0,
                Array.Empty<SelectedSignal>()));

    private static T GetField<T>(MainWindow window, string name)
        where T : class
    {
        var (field, owner) = AnalysisField(window, name);
        return (T)field.GetValue(owner)!;
    }

    private static T GetField<T>(CsvTemplateEditorWindow window, string name)
        where T : class =>
        (T)typeof(CsvTemplateEditorWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static void SetField<T>(MainWindow window, string name, T value)
    {
        var (field, owner) = AnalysisField(window, name); field.SetValue(owner, value);
    }

    private static T GetValue<T>(MainWindow window, string name)
    {
        var (field, owner) = AnalysisField(window, name); return (T)field.GetValue(owner)!;
    }

    private static (FieldInfo Field, object Owner) AnalysisField(MainWindow window, string name)
    {
        var field = typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        return field is not null ? (field, window) :
            (typeof(AnalysisWorkspaceControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name), window.AnalysisWorkspace);
    }

    private static T GetValue<T>(CsvTemplateEditorWindow window, string name) =>
        (T)typeof(CsvTemplateEditorWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static CsvTemplateEditorWindow CreateCsvTemplateEditor(
        MainWindow window,
        bool useCurrentTemplate)
    {
        var method = typeof(AnalysisWorkspaceControl).GetMethod(
            "CreateCsvTemplateEditor",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(
            method,
            Is.Not.Null,
            "MainWindow should distinguish the toolbar and bottom CSV template editor entry points.");
        return (CsvTemplateEditorWindow)method!.Invoke(
            window.AnalysisWorkspace,
            [useCurrentTemplate])!;
    }

    private static object? InvokePrivate(MainWindow window, string name, params object?[] parameters)
    {
        var shellMethod = typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        return shellMethod is not null ? shellMethod.Invoke(window, parameters) : typeof(AnalysisWorkspaceControl)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.AnalysisWorkspace, parameters);
    }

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

    private static string WriteTempFile(string fileName)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}-{fileName}");
        File.WriteAllText(path, string.Empty);
        return path;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                Directory.Exists(Path.Combine(directory.FullName, "code")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
