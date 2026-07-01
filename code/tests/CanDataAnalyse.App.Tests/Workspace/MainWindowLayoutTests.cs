using System.Reflection;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Exporting;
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
                GetField<Button>(window, "ExportExcelButton").IsEnabled,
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
            Assert.That(exportedSeries.Timestamps, Is.EqualTo(new[] { 0d, 60d, 120d }));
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
            Assert.That(column.Width.Value, Is.EqualTo(280));
            Assert.That(column.MinWidth, Is.EqualTo(230));
            Assert.That(column.MaxWidth, Is.EqualTo(360));
        });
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

        Assert.Multiple(() =>
        {
            Assert.That(GetField<CheckBox>(window, "OnlySelectedSignalsCheckBox"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ClearSignalSearchButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "CollapseSignalPanelButton"), Is.Not.Null);
            Assert.That(GetField<Button>(window, "ExpandSignalPanelButton"), Is.Not.Null);
            Assert.That(headerGrid.ColumnDefinitions, Has.Count.EqualTo(3));
            Assert.That(Grid.GetColumn(GetField<TextBlock>(window, "SelectedSignalCountText")), Is.EqualTo(1));
            Assert.That(Grid.GetColumn(GetField<Button>(window, "CollapseSignalPanelButton")), Is.EqualTo(2));
            Assert.That(GetField<Border>(window, "SignalPanelContent").Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(GetField<Border>(window, "SignalPanelCollapsedRail").Visibility, Is.EqualTo(Visibility.Collapsed));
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
                typeof(MainWindow).GetMethod(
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
    public void Main_toolbar_contains_follow_controls()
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
    public void Follow_state_badge_is_visible_and_separate_from_detail_status()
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

        typeof(MainWindow)
            .GetMethod(
                "RefreshCsvMatchStatus",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(
                window,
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

        var text = (string)typeof(MainWindow)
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
        var controller = (MainWorkspaceController)typeof(MainWindow)
            .GetField(
                "_controller",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        controller.SetLog("sample.asc", null, null);

        typeof(MainWindow)
            .GetMethod(
                "RefreshCsvMatchStatus",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { controller.CsvTemplateMatch });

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
    public void CsvTemplateEditorShowsOnlyRelevantTimestampOptions()
    {
        var window = new CsvTemplateEditorWindow();
        var relative = GetField<RadioButton>(window, "RelativeTimeRadioButton");
        var dateTime = GetField<RadioButton>(window, "DateTimeRadioButton");
        var trailing = GetField<RadioButton>(window, "TrailingTimeRadioButton");
        var numericPanel = GetField<FrameworkElement>(window, "NumericTimeOptionsPanel");
        var textPanel = GetField<FrameworkElement>(window, "TextTimeOptionsPanel");
        var fixedPanel = GetField<FrameworkElement>(window, "FixedTimeOptionsPanel");

        trailing.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Visible));
        });

        relative.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
        });

        dateTime.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(numericPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(textPanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(fixedPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(
                GetField<TextBlock>(window, "TimestampPatternHintText").Text,
                Does.Contain("可选"));
        });
    }

    [Test]
    public void CsvTemplateEditorSwitchesDataMappingPanelsAndUsesRoundedCards()
    {
        var window = new CsvTemplateEditorWindow();
        var single = GetField<RadioButton>(window, "SingleDataFormatRadioButton");
        var multiple = GetField<RadioButton>(window, "MultipleDataFormatRadioButton");
        var singlePanel = GetField<FrameworkElement>(window, "SingleDataMappingPanel");
        var multiplePanel = GetField<FrameworkElement>(window, "MultipleDataMappingPanel");

        single.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(singlePanel.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(multiplePanel.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(window.Resources["EditorSectionCardStyle"], Is.TypeOf<Style>());
        });

        multiple.IsChecked = true;
        Assert.Multiple(() =>
        {
            Assert.That(singlePanel.Visibility, Is.EqualTo(Visibility.Collapsed));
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
    public void CsvTemplateEditorSavesOnlyOptionsRelevantToSelectedModes()
    {
        var window = new CsvTemplateEditorWindow();
        GetField<RadioButton>(window, "RelativeTimeRadioButton").IsChecked = true;
        GetField<TextBox>(window, "TimestampPatternTextBox").Text = "stale-pattern";
        GetField<RadioButton>(window, "SingleDataFormatRadioButton").IsChecked = true;
        GetField<TextBox>(window, "DataColumnTextBox").Text = "20";
        GetField<TextBox>(window, "Data0ColumnTextBox").Text = "21";

        var singleTemplate = (CsvTemplate)typeof(CsvTemplateEditorWindow)
            .GetMethod(
                "CreateTemplateFromEditor",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

        GetField<RadioButton>(window, "DateTimeRadioButton").IsChecked = true;
        GetField<TextBox>(window, "TimestampPatternTextBox").Text =
            "yyyy/MM/dd HH:mm:ss.fff";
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
            Assert.That(singleTemplate.TimestampPattern, Is.Null);
            Assert.That(singleTemplate.Columns.Data, Is.EqualTo(20));
            Assert.That(singleTemplate.Columns.DataColumns, Is.Empty);
            Assert.That(multipleTemplate.TimestampFormat, Is.EqualTo(CsvTimestampFormat.DateTimeText));
            Assert.That(
                multipleTemplate.TimestampPattern,
                Is.EqualTo("yyyy/MM/dd HH:mm:ss.fff"));
            Assert.That(multipleTemplate.Columns.Data, Is.Null);
            Assert.That(
                multipleTemplate.Columns.DataColumns,
                Is.EqualTo(Enumerable.Range(20, 8)));
        });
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
        where T : class =>
        (T)typeof(MainWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static T GetField<T>(CsvTemplateEditorWindow window, string name)
        where T : class =>
        (T)typeof(CsvTemplateEditorWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static void SetField<T>(MainWindow window, string name, T value) =>
        typeof(MainWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, value);

    private static T GetValue<T>(MainWindow window, string name) =>
        (T)typeof(MainWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static object? InvokePrivate(MainWindow window, string name, params object?[] parameters) =>
        typeof(MainWindow)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, parameters);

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
}
