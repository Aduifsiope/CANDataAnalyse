using System.IO;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.App.Windowing;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;
using CanDataAnalyse.Devices.Session;
using Microsoft.Win32;

namespace CanDataAnalyse.App;

public partial class MainWindow : Window, IWorkspaceTemplateSelector, IWorkspaceReplacementPrompt
{
    private readonly MainWorkspaceController _controller = new();
    private readonly CsvTemplateSerializer _templateSerializer = new();
    private readonly CsvTemplateLibrary _templateLibrary = new();
    private readonly IDbcParser _dbcParser = new DbcParserLibAdapter();
    private readonly WorkspaceImportCoordinator _importCoordinator;
    private readonly CsvTemplateMatchService _csvTemplateMatchService;
    private readonly CsvTemplateDiscoveryService _csvTemplateDiscoveryService;
    private int _csvTemplateDiscoveryRunId;
    private CancellationTokenSource? _generationCancellation;
    private LogFollowController? _followController;
    private LiveChartLogSeriesSession? _liveSession;
    private DispatcherTimer? _followTimer;
    private Popup? _followSettingsPopup;
    private ComboBox? _followPopupPollIntervalBox;
    private ComboBox? _followPopupWindowBox;
    private ChartLogSeriesLoadResult? _pendingFollowRenderResult;
    private LiveChartLogSeriesSession? _pendingFollowRenderSession;
    private TimeSpan? _pendingFollowRenderWindow;
    private bool _pendingFollowRenderLatestActive;
    private ChartLogSeriesLoadResult? _deferredFollowRenderResult;
    private LiveChartLogSeriesSession? _deferredFollowRenderSession;
    private TimeSpan? _deferredFollowRenderWindow;
    private bool _deferredFollowRenderLatestActive;
    private bool _isFollowRenderScheduled;
    private bool _isFollowRenderFrozen;
    private int _isFollowTickRunning;
    private long _followSessionRevision;
    private CancellationTokenSource? _followStartupCancellation;
    private bool _isGenerating;
    private bool _isFollowing;
    private bool _isFollowLatestActive = true;
    private GridLength _expandedSignalPanelWidth = new(280);
    private readonly ILocalizationService? _localization;
    private readonly Size _configuredMinimumWindowSize;
    private bool _isConstrainingToWorkArea;
    private readonly DispatcherTimer? _onlineCanStatusTimer;
    private readonly DispatcherTimer _onlineChartTimer;
    private OnlineCanDisplayPump? _onlineChartPump;
    private TimeSpan _onlineHistoryDuration = TimeSpan.FromMinutes(30);
    private OnlineCanSession? _onlineChartSession;
    private OnlineDisplaySource? _onlineChartSource;
    private IReadOnlyList<ChartSeriesSource> _offlineChartSources = Array.Empty<ChartSeriesSource>();
    private readonly HashSet<ChartSeriesKey> _onlinePlottedKeys = new();
    private long _onlineChartRevision = -1;
    private long _onlineChartLastEvictedCount;
    private long _onlineChartLastStatusTick;
    private bool _onlineChartMode;
    private bool _onlineFollowLatest = true;
    private bool _onlineWasMinimized;
    private ProtocolTestWindow? _protocolTestWindow;
    private bool _protocolRecoveryChecked;

    public MainWindow()
    {
        InitializeComponent();
        _configuredMinimumWindowSize = new Size(MinWidth, MinHeight);
        ContentRendered += MainWindow_ContentRendered;
        StateChanged += MainWindow_StateChanged;
        _localization = LocalizationRuntime.IsInitialized
            ? LocalizationRuntime.Current
            : null;
        _importCoordinator = new WorkspaceImportCoordinator(
            _controller,
            _dbcParser,
            this,
            this);
        _csvTemplateMatchService = new CsvTemplateMatchService(_controller);
        _csvTemplateDiscoveryService = new CsvTemplateDiscoveryService(
            _templateLibrary);
        _csvTemplateMatchService.MatchChanged += (_, result) =>
            Dispatcher.Invoke(() => RefreshCsvMatchStatus(result));
        _onlineChartTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(50), DispatcherPriority.Background,
            (_, _) => OnlineChartTimer_Tick(), Dispatcher);
        _onlineChartTimer.Start();

        SignalSortModeComboBox.SelectedIndex = 0;
        SignalTree.ItemsSource = _controller.VisibleMessages;
        ChartWorkspace.ExportAvailabilityChanged +=
            (_, _) => RefreshExportAvailability();
        ChartWorkspace.UserViewportChanged += ChartWorkspace_UserViewportChanged;
        Closing += async (_, args) =>
        {
            if (_protocolTestWindow is { IsClosed: false } tests)
            {
                args.Cancel = true;
                if (await tests.RequestCloseAsync()) { _protocolTestWindow = null; Close(); }
                return;
            }
            if (_localization is not null)
            {
                _localization.CultureChanged -= Localization_CultureChanged;
            }

            _generationCancellation?.Cancel();
            _followTimer?.Stop();
            _followController?.Stop();
            _onlineCanStatusTimer?.Stop();
            _onlineChartTimer.Stop();
            _onlineChartPump?.Model.EndDisplayTimeline();
            _onlineChartPump = null;
            if (Application.Current is App { OnlineCanIfInitialized: { } onlineCan })
            {
                onlineCan.StateChanged -= OnlineCan_StateChanged;
            }
            _csvTemplateMatchService.Dispose();
            _csvTemplateDiscoveryService.Dispose();
        };
        if (_localization is not null)
        {
            _localization.CultureChanged += Localization_CultureChanged;
        }

        UpdateLanguageMenuChecks();
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        RefreshExportAvailability();
        RefreshFollowAvailability();
        FollowStatusText.Text = T(
            "Follow.Status.NotStarted",
            "实时跟随：未启动");

        if (Application.Current is App { OnlineCanIfInitialized: { } onlineCan })
        {
            onlineCan.StateChanged += OnlineCan_StateChanged;
            _onlineCanStatusTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(500),
                DispatcherPriority.Background,
                (_, _) => RefreshOnlineCanStatus(),
                Dispatcher);
            _onlineCanStatusTimer.Start();
            RefreshOnlineCanStatus();
            SyncOnlineChartSource();
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.G &&
            Keyboard.Modifiers == ModifierKeys.Control &&
            GenerateChartButton.IsEnabled)
        {
            GenerateChart_Click(GenerateChartButton, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.D &&
            Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            ShowOnlineCanConsole();
            e.Handled = true;
        }
    }

    private void OnlineCan_Click(object sender, RoutedEventArgs e) => ShowOnlineCanConsole();

    private void ProtocolTest_Click(object sender, RoutedEventArgs e)
    {
        if (_protocolTestWindow is null || _protocolTestWindow.IsClosed)
            _protocolTestWindow = new ProtocolTestWindow { Owner = this };
        _protocolTestWindow.Show();
        if (_protocolTestWindow.WindowState == WindowState.Minimized) _protocolTestWindow.WindowState = WindowState.Normal;
        _protocolTestWindow.Activate();
    }

    private void ShowOnlineCanConsole()
    {
        if (Application.Current is App app)
        {
            app.ShowOnlineCanConsole(this, _controller.Database);
        }
    }

    private void OnlineCan_StateChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                RefreshOnlineCanStatus();
                SyncOnlineChartSource();
            });
            return;
        }

        RefreshOnlineCanStatus();
        SyncOnlineChartSource();
    }

    private async void OnlineChart_Click(object sender, RoutedEventArgs e)
    {
        if (_onlineChartMode)
        {
            _onlineChartPump?.Model.EndDisplayTimeline();
            _onlineChartMode = false;
            _onlineFollowLatest = true;
            _onlinePlottedKeys.Clear();
            ChartWorkspace.SetSources(_offlineChartSources);
            OnlineChartButton.Content = T("Online.Chart.Start", "在线曲线");
            ResumeOnlineChartButton.Visibility = Visibility.Collapsed;
            OnlineChartStatusText.Text = string.Empty;
            return;
        }

        if (_isFollowing || _controller.Database is null ||
            _controller.SelectedSignals.Count == 0)
        {
            ShowBlockingError(T("Online.Chart.Start", "在线曲线"),
                T("Online.Chart.RequireSelection", "请先停止文件跟随并加载 DBC、选择信号。"));
            return;
        }
        SyncOnlineChartSource();
        if (_onlineChartPump is null || _onlineChartSource is null)
        {
            ShowBlockingError(T("Online.Chart.Start", "在线曲线"),
                T("Online.Chart.RequireChannel", "请先在在线设备中启动并选择一个 CAN 通道。"));
            return;
        }

        _onlineChartMode = true;
        _onlineChartPump.Model.BeginDisplayTimeline();
        ChartWorkspace.SetOnlineTimeAnchor(null);
        _onlineFollowLatest = true;
        OnlineChartButton.Content = T("Online.Chart.Stop", "返回离线");
        try
        {
            await UpdateOnlineChartSelectionAsync();
        }
        catch (Exception exception)
        {
            _onlineChartPump?.Model.EndDisplayTimeline();
            _onlineChartMode = false;
            OnlineChartButton.Content = T("Online.Chart.Start", "在线曲线");
            ShowBlockingError(T("Online.Chart.Start", "在线曲线"), exception.Message);
        }
    }

    internal OnlineHistorySettingsWindow CreateMainSettings() => new(
        OnlineHistorySetting.ChartDuration, (int)_onlineHistoryDuration.TotalMinutes);

    private void MainSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = CreateMainSettings();
        dialog.Owner = this;
        if (dialog.ShowDialog() == true) ApplyChartHistoryDuration(dialog.Value);
    }

    internal void ApplyChartHistoryDuration(int minutes)
    {
        if (minutes is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(minutes));
        _onlineHistoryDuration = TimeSpan.FromMinutes(minutes);
        (Application.Current as App)?.OnlineCanIfInitialized?.DisplayPump.Model.SetHistoryDuration(_onlineHistoryDuration);
    }

    private void ResumeOnlineChart_Click(object sender, RoutedEventArgs e)
    {
        ChartWorkspace.ResumeOnlineFollowLatest();
        _onlineFollowLatest = true;
        ResumeOnlineChartButton.Visibility = Visibility.Collapsed;
    }

    private void SyncOnlineChartSource()
    {
        if (Application.Current is not App { OnlineCanIfInitialized: { } onlineCan }) return;
        var session = onlineCan.ActiveSession;
        if (!ReferenceEquals(session, _onlineChartSession))
        {
            _onlineChartSession = session;
            _onlineChartPump = session is null ? null : onlineCan.DisplayPump;
            _onlineChartPump?.Model.SetHistoryDuration(_onlineHistoryDuration);
            if (_onlineChartMode) _onlineChartPump?.Model.BeginDisplayTimeline();
        }

        var source = onlineCan.DisplaySource;
        if (source is not null && (session is null ||
            session.GetSnapshot() is not { DeviceState: CanDeviceSessionState.Open } snapshot ||
            !snapshot.Channels.Any(channel =>
                channel.ChannelIndex == source.ChannelIndex &&
                channel.State == CanChannelState.Running)))
        {
            source = null;
        }
        if (_onlineChartSource == source) return;
        _onlineChartSource = source;
        _onlineChartPump?.SetSource(source);
        _onlineChartRevision = -1;
        _onlinePlottedKeys.Clear();
        if (_onlineChartPump is not null && _controller.Database is { } database)
            _ = UpdateOnlineChartSelectionAsync(database);
        if (_onlineChartMode) RebuildOnlineChart();
    }

    private Task UpdateOnlineChartSelectionAsync() =>
        _controller.Database is { } database
            ? UpdateOnlineChartSelectionAsync(database)
            : Task.CompletedTask;

    private async Task UpdateOnlineChartSelectionAsync(CanDatabase database)
    {
        var pump = _onlineChartPump;
        if (pump is null) return;
        try
        {
            await pump.Model.SetSelectionAsync(
                database, _controller.SelectedSignals.ToArray());
            if (_onlineChartMode && ReferenceEquals(pump, _onlineChartPump))
                _ = Dispatcher.BeginInvoke(RebuildOnlineChart);
        }
        catch (Exception exception)
        {
            if (_onlineChartMode)
                _ = Dispatcher.BeginInvoke(() => OnlineChartStatusText.Text = exception.Message);
        }
    }

    private void OnlineChartTimer_Tick()
    {
        if (!_onlineChartMode || _onlineChartPump is null) return;
        if (WindowState == WindowState.Minimized) return;
        var update = _onlineChartPump.Model.Drain(_onlineChartRevision, 20_000);
        ChartWorkspace.SetOnlineTimeAnchor(update.TimeAnchor);
        if (update.Rebuild || update.Samples.Any(sample =>
                !_onlinePlottedKeys.Contains(ChartSeriesKey.From(sample.Signal))))
        {
            RebuildOnlineChart();
            return;
        }
        _onlineChartRevision = update.Revision;
        var evicted = update.EvictedSampleCount != _onlineChartLastEvictedCount;
        if (update.Samples.Count > 0 || evicted)
        {
            ChartWorkspace.AppendOnlineSamples(
                update.Samples, update.FirstRetainedSequence, _onlineFollowLatest);
            _onlineChartLastEvictedCount = update.EvictedSampleCount;
        }
        var now = Environment.TickCount64;
        if (now - _onlineChartLastStatusTick < 500) return;
        _onlineChartLastStatusTick = now;
        var recording = (Application.Current as App)?.OnlineCanIfInitialized?.RecordingSnapshot;
        var recordingStatus = recording is { IsComplete: false }
            ? T("Online.Chart.RecordingIncomplete", "录制不完整")
            : recording is { IsRecording: true }
                ? T("Online.Chart.Recording", "录制中")
                : T("Online.Chart.NotRecording", "未录制；淘汰数据无法找回");
        var onlineWorkspace = (Application.Current as App)?.OnlineCanIfInitialized;
        var dataStatus = onlineWorkspace?.FirstRejectedDisplaySequence is { } firstRejected &&
                         onlineWorkspace.LastRejectedDisplaySequence is { } lastRejected
            ? string.Format(CultureInfo.CurrentCulture,
                T("Online.Chart.MissingRange", "在线曲线缺帧：会话序号 {0:N0}–{1:N0}"),
                firstRejected, lastRejected)
            : update.IsIncomplete || _onlineChartPump.Failure is not null
            ? T("Online.Chart.Incomplete", "在线曲线数据不完整，请检查接收队列。")
            : update.TimeAnchor is null
                ? T("Online.Chart.WaitingTimestamp", "在线曲线：等待第一帧有效设备时间")
            : update.LatestTimeSeconds is null
                ? T("Online.Chart.Waiting", "在线曲线：等待所选信号数据")
                : string.Format(CultureInfo.CurrentCulture,
                    T("Online.Chart.Range", "在线曲线：最早 {0}，最新 {1}"),
                    update.TimeAnchor.FormatTimestamp(update.EarliestTimeSeconds ?? update.LatestTimeSeconds.Value),
                    update.TimeAnchor.FormatTimestamp(update.LatestTimeSeconds.Value));
        OnlineChartStatusText.Text = string.Format(CultureInfo.CurrentCulture,
            T("Online.Chart.Stats", "{0}  帧缓存 {1:N0}，点缓存 {2:N0}，待绘 {3:N0}  {4}"),
            dataStatus, update.RetainedFrameCount, update.RetainedSampleCount,
            update.PendingSampleCount, recordingStatus);
    }

    private void ClearOfflineChartSources()
    {
        _offlineChartSources = Array.Empty<ChartSeriesSource>();
        if (!_onlineChartMode)
            ChartWorkspace.SetSources(_offlineChartSources);
    }

    private void RebuildOnlineChart()
    {
        if (!_onlineChartMode || _onlineChartPump is null) return;
        var snapshot = GetOnlineChartSnapshot();
        _onlinePlottedKeys.Clear();
        foreach (var source in snapshot.Sources) _onlinePlottedKeys.Add(source.Key);
        ChartWorkspace.StartOnlineSources(
            snapshot.Sources, snapshot.Samples, GetOnlineChartSnapshot,
            _onlineFollowLatest);
    }

    private (IReadOnlyList<ChartSeriesSource> Sources,
        IReadOnlyList<OnlineSignalSample> Samples) GetOnlineChartSnapshot()
    {
        var update = _onlineChartPump?.Model.Drain(-1, int.MaxValue);
        if (update is null)
            return (Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>());
        ChartWorkspace.SetOnlineTimeAnchor(update.TimeAnchor);
        _onlineChartRevision = update.Revision;
        _onlineChartLastEvictedCount = update.EvictedSampleCount;
        var database = _controller.Database;
        var representativeSamples = new Dictionary<ChartSeriesKey, OnlineSignalSample>();
        foreach (var sample in update.Samples)
            representativeSamples[ChartSeriesKey.From(sample.Signal)] = sample;
        var sources = representativeSamples.Values
            .Select(sample =>
            {
                var selected = sample.Signal;
                var signal = database?.Messages.FirstOrDefault(message =>
                    message.Id == selected.MessageId && message.Format == selected.MessageFormat)?
                    .Signals.FirstOrDefault(item => item.Name == selected.SignalName);
                return new ChartSeriesSource(new SignalTimeSeries(
                    selected,
                    new[] { sample.TimeSeconds },
                    new[] { sample.Value },
                    new[] { sample.RawValue }), signal?.ValueDescriptions);
            }).ToArray();
        return (sources, update.Samples);
    }

    private void RefreshOnlineCanStatus()
    {
        var onlineCan = (Application.Current as App)?.OnlineCanIfInitialized;
        if (onlineCan?.ActiveSession is not { } session)
        {
            OnlineCanHealthText.Text = T(
                "Online.Health.Disconnected",
                "在线设备状态：未连接");
            ApplyOnlineCanBadge(
                T("Online.State.Disconnected", "在线设备：未连接"),
                Color.FromRgb(226, 232, 240),
                Color.FromRgb(203, 213, 225),
                Color.FromRgb(51, 65, 85));
            ApplyOnlineIntegrityAlert(onlineCan);
            return;
        }

        var snapshot = session.GetSnapshot();
        var running = snapshot.Channels
            .Where(channel => channel.State == CanChannelState.Running)
            .Select(channel => $"CAN{channel.ChannelIndex + 1}")
            .ToArray();
        var receiveRate = snapshot.Channels.Sum(channel => channel.ReceiveFramesPerSecond);
        var knownDrops = snapshot.Channels.Sum(channel =>
            channel.KnownDeviceDrops +
            channel.KnownDeviceOverflows +
            channel.ApplicationQueueOverflows);
        var queueDepth = snapshot.Channels.Sum(channel => channel.IngressQueueDepth);
        OnlineCanHealthText.Text = string.Format(
            CultureInfo.CurrentCulture,
            T(
                "Online.Health.Format",
                "在线设备：{0}  通道：{1}  Rx：{2:N0} 帧/s  已知丢帧：{3:N0}  队列：{4:N0}  时钟：{5}"),
            session.Device.DisplayName,
            running.Length == 0 ? "--" : string.Join(" / ", running),
            receiveRate,
            knownDrops,
            queueDepth,
            snapshot.Integrity == CanSessionIntegrity.TimeContinuityLost
                ? T("Online.Health.ClockFault", "异常")
                : T("Online.Health.ClockHealthy", "正常"));
        if (snapshot.DeviceState == CanDeviceSessionState.Faulted ||
            snapshot.Integrity != CanSessionIntegrity.Complete)
        {
            ApplyOnlineCanBadge(
                T("Online.State.Faulted", "在线设备：故障/数据不完整"),
                Color.FromRgb(254, 226, 226),
                Color.FromRgb(239, 68, 68),
                Color.FromRgb(153, 27, 27));
            ApplyOnlineIntegrityAlert(onlineCan);
            return;
        }

        var text = running.Length == 0
            ? T("Online.State.Connected", "在线设备：已连接")
            : string.Format(
                CultureInfo.CurrentCulture,
                T("Online.State.RunningFormat", "在线：{0} 运行中"),
                string.Join(" / ", running));
        ApplyOnlineCanBadge(
            text,
            Color.FromRgb(220, 252, 231),
            Color.FromRgb(34, 197, 94),
            Color.FromRgb(22, 101, 52));
        ApplyOnlineIntegrityAlert(onlineCan);
    }

    private void ApplyOnlineIntegrityAlert(OnlineCanWorkspaceService? workspace)
    {
        if (workspace?.IntegrityAlert is not { Diagnostic: not null } alert) return;
        var pending = alert.RequiresAcknowledgement;
        ApplyOnlineCanBadge(T(pending ? "OnlineConsole.Integrity.Unacknowledged" : "OnlineConsole.Integrity.Acknowledged",
            pending ? "完整性告警：待确认" : "完整性告警：已确认"),
            pending ? Color.FromRgb(254, 226, 226) : Color.FromRgb(254, 243, 199),
            pending ? Color.FromRgb(239, 68, 68) : Color.FromRgb(245, 158, 11),
            pending ? Color.FromRgb(153, 27, 27) : Color.FromRgb(146, 64, 14));
    }

    private void ApplyOnlineCanBadge(
        string text,
        Color background,
        Color border,
        Color foreground)
    {
        OnlineCanStateBadgeText.Text = text;
        OnlineCanStateBadge.Background = new SolidColorBrush(background);
        OnlineCanStateBadge.BorderBrush = new SolidColorBrush(border);
        OnlineCanStateBadgeText.Foreground = new SolidColorBrush(foreground);
    }

    private async void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ConstrainToCurrentWorkArea();
        if (_protocolRecoveryChecked) return;
        _protocolRecoveryChecked = true;
        try
        {
            var drafts = await ProtocolTestDocument.CreateDefaultRevisionStore().GetRecoveryAsync();
            if (!IsLoaded || drafts.Drafts.Count + drafts.Failures.Count == 0) return;
            if (MessageBox.Show(this, ProtocolTestUi.Text("Test.StartupRecovery"), ProtocolTestUi.Text("Test.Title"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ProtocolTest_Click(this, new RoutedEventArgs());
            await _protocolTestWindow!.ShowRecoveryAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { DragImportStatusText.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message); }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            _onlineWasMinimized = true;
            return;
        }
        if (_onlineWasMinimized)
        {
            _onlineWasMinimized = false;
            if (_onlineChartMode) _ = Dispatcher.BeginInvoke(RebuildOnlineChart);
        }
        if (WindowState == WindowState.Maximized)
        {
            MaxWidth = double.PositiveInfinity;
            MaxHeight = double.PositiveInfinity;
        }
        else if (WindowState == WindowState.Normal)
        {
            Dispatcher.BeginInvoke(ConstrainToCurrentWorkArea);
        }
    }

    private void ConstrainToCurrentWorkArea()
    {
        if (_isConstrainingToWorkArea || WindowState != WindowState.Normal)
        {
            return;
        }

        var workArea = GetCurrentMonitorWorkArea();
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        _isConstrainingToWorkArea = true;
        try
        {
            MinWidth = Math.Min(_configuredMinimumWindowSize.Width, workArea.Width);
            MinHeight = Math.Min(_configuredMinimumWindowSize.Height, workArea.Height);
            MaxWidth = workArea.Width;
            MaxHeight = workArea.Height;

            var width = ActualWidth > 0 ? ActualWidth : Width;
            var height = ActualHeight > 0 ? ActualHeight : Height;
            var bounds = WindowWorkAreaBounds.Clamp(
                new Rect(Left, Top, width, height),
                workArea);
            Width = bounds.Width;
            Height = bounds.Height;
            Left = bounds.Left;
            Top = bounds.Top;
        }
        finally
        {
            _isConstrainingToWorkArea = false;
        }
    }

    private Rect GetCurrentMonitorWorkArea()
    {
        var fallbackWorkArea = SystemParameters.WorkArea;
        var source = PresentationSource.FromVisual(this);
        var transformFromDevice = source?.CompositionTarget?.TransformFromDevice
            ?? Matrix.Identity;
        return WindowMonitorWorkArea.GetForWindow(
            new WindowInteropHelper(this).Handle,
            transformFromDevice,
            fallbackWorkArea);
    }

    private async void OpenDbc_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = T("Dialog.OpenDbc.Title", "选择 DBC 文件"),
            Filter = T("Dialog.OpenDbc.Filter", "DBC 文件 (*.dbc)|*.dbc"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ImportFromFileButtonAsync(new[] { dialog.FileName });
        }
    }

    private async void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = T("Dialog.OpenLog.Title", "选择 CAN 日志"),
            Filter = T(
                "Dialog.OpenLog.Filter",
                "CAN 日志 (*.asc;*.csv)|*.asc;*.csv|ASC 日志 (*.asc)|*.asc|CSV 日志 (*.csv)|*.csv"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ImportFromFileButtonAsync(new[] { dialog.FileName });
        }
    }

    private void CsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        OpenCsvTemplateEditor(useCurrentTemplate: false);
    }

    private void EditCsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        OpenCsvTemplateEditor(useCurrentTemplate: true);
    }

    private CsvTemplateEditorWindow CreateCsvTemplateEditor(
        bool useCurrentTemplate) =>
        new(
            _templateLibrary,
            useCurrentTemplate ? _controller.CsvTemplate : null,
            useCurrentTemplate ? _controller.CsvTemplatePath : null,
            useCurrentTemplate && _controller.RequiresCsvTemplateMatch
                ? _controller.LogPath
                : null);

    private void OpenCsvTemplateEditor(bool useCurrentTemplate)
    {
        var editor = CreateCsvTemplateEditor(useCurrentTemplate);
        editor.Owner = this;
        editor.ShowDialog();
        if (editor.LastSavedTemplatePath is null)
        {
            return;
        }

        try
        {
            var template = _templateSerializer.Load(editor.LastSavedTemplatePath);
            if (_controller.LogPath is not null &&
                Path.GetExtension(_controller.LogPath)
                    .Equals(".csv", StringComparison.OrdinalIgnoreCase))
            {
                ClearOfflineChartSources();
                StartCsvTemplateDiscovery();
            }

            DiagnosticSummaryText.Text = F(
                "Status.CurrentTemplateFormat",
                "当前 CSV 模板：{0}",
                Path.GetFileName(editor.LastSavedTemplatePath));
            RefreshFileStatus();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowBlockingError(T("Error.TemplateLoad", "CSV 模板加载失败"), exception.Message);
        }
    }

    private async void GenerateChart_Click(object sender, RoutedEventArgs e)
    {
        if (_isFollowing)
        {
            ShowBlockingError(
                T("Error.CannotGenerate", "无法生成曲线"),
                T("Error.StopFollowFirst", "请先停止实时跟随。"));
            return;
        }

        if (_generationCancellation is not null)
        {
            return;
        }

        _generationCancellation = new CancellationTokenSource();
        SetGeneratingState(true);
        GenerationProgressBar.Value = 0;
        DiagnosticSummaryText.Text = T("Status.Parsing", "正在解析日志并解码信号...");
        var progress = new Progress<LogParseProgress>(UpdateProgress);

        try
        {
            var cancellationToken = _generationCancellation.Token;
            var result = await Task.Run(
                () => _controller.GenerateAsync(progress, cancellationToken),
                CancellationToken.None);

            if (result.IsStale)
            {
                return;
            }

            if (result.ParseSummary.Status == LogParseStatus.Canceled)
            {
                ClearOfflineChartSources();
                DiagnosticSummaryText.Text = T("Status.Canceled", "已取消。");
                GenerationProgressBar.Value = 0;
                return;
            }

            ProgressDetailText.Text = T("Status.Generating", "生成曲线");
            _offlineChartSources = result.Sources;
            if (!_onlineChartMode) ChartWorkspace.SetSources(result.Sources);
            GenerationProgressBar.Value = 100;
            ProgressDetailText.Text =
                F(
                    "Status.CompletedProgressFormat",
                    "100%    {0:N0} 行",
                    result.ParseSummary.TotalLines);
            ShowGenerationSummary(result);
        }
        catch (InvalidOperationException exception)
        {
            ShowBlockingError(T("Error.CannotGenerate", "无法生成曲线"), exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidDataException or DecoderFallbackException or
            NotSupportedException)
        {
            _controller.ClearGeneratedResult();
            ClearOfflineChartSources();
            GenerationProgressBar.Value = 0;
            DiagnosticSummaryText.Text =
                T("Status.GenerationFailed", "曲线生成失败。");
            ShowBlockingError(T("Error.GenerationFailed", "曲线生成失败"), exception.Message);
        }
        finally
        {
            _generationCancellation.Dispose();
            _generationCancellation = null;
            SetGeneratingState(false);
        }
    }

    private void CancelGeneration_Click(object sender, RoutedEventArgs e)
    {
        CancelGenerationButton.IsEnabled = false;
        DiagnosticSummaryText.Text = T("Status.Canceling", "正在取消...");
        _generationCancellation?.Cancel();
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (!ChartWorkspace.HasVisibleSeries)
        {
            ShowBlockingError(
                T("Error.CannotExportPng", "无法导出 PNG"),
                T("Error.NoVisibleCurves", "当前没有可导出的可见曲线。"));
            RefreshExportAvailability();
            return;
        }

        var optionsWindow = new PngExportWindow(ChartWorkspace.PlotPixelSize)
        {
            Owner = this
        };
        if (optionsWindow.ShowDialog() != true ||
            optionsWindow.SelectedOptions is null)
        {
            return;
        }

        var defaults = PngExportFileDefaults.Create(
            _controller.LogPath,
            DateTimeOffset.Now);
        var dialog = new SaveFileDialog
        {
            Title = T("Dialog.ExportPng.Title", "导出曲线 PNG"),
            Filter = T("Dialog.ExportPng.Filter", "PNG 图片 (*.png)|*.png"),
            DefaultExt = ".png",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaults.FileName
        };
        if (defaults.InitialDirectory is not null)
        {
            dialog.InitialDirectory = defaults.InitialDirectory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            using (SuspendFollowRenderingForExport())
            {
                ChartWorkspace.ExportPng(
                    dialog.FileName,
                    optionsWindow.SelectedOptions);
            }

            DiagnosticSummaryText.Text =
                F("Status.PngExportedFormat", "PNG 已导出：{0}", dialog.FileName);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or
            NotSupportedException)
        {
            ShowBlockingError(T("Error.PngExportFailed", "PNG 导出失败"), exception.Message);
        }
    }

    private void ExportExcel_Click(object sender, RoutedEventArgs e)
    {
        if (_isFollowing)
        {
            ShowBlockingError(
                T("Error.CannotExportExcel", "无法导出 Excel"),
                T("Error.StopFollowBeforeExcel", "请先停止实时跟随后再导出 Excel。"));
            RefreshExportAvailability();
            return;
        }

        if (!_controller.HasGeneratedResult ||
            _controller.GeneratedSources.Count == 0)
        {
            ShowBlockingError(
                T("Error.CannotExportExcel", "无法导出 Excel"),
                T("Error.NoParsedData", "当前没有可导出的解析数据。"));
            RefreshExportAvailability();
            return;
        }

        var optionsWindow = new ExcelExportWindow
        {
            Owner = this
        };
        if (optionsWindow.ShowDialog() != true ||
            optionsWindow.SelectedOptions is null)
        {
            return;
        }

        var defaults = ExcelExportFileDefaults.Create(
            _controller.LogPath,
            DateTimeOffset.Now);
        var dialog = new SaveFileDialog
        {
            Title = T("Dialog.ExportExcel.Title", "导出解析数据 Excel"),
            Filter = T("Dialog.ExportExcel.Filter", "Excel 工作簿 (*.xlsx)|*.xlsx"),
            DefaultExt = ".xlsx",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaults.FileName
        };
        if (defaults.InitialDirectory is not null)
        {
            dialog.InitialDirectory = defaults.InitialDirectory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            new ExcelDataExporter().Export(
                dialog.FileName,
                _controller.GeneratedSources,
                optionsWindow.SelectedOptions);
            DiagnosticSummaryText.Text =
                F("Status.ExcelExportedFormat", "Excel 已导出：{0}", dialog.FileName);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or
            NotSupportedException)
        {
            ShowBlockingError(T("Error.ExcelExportFailed", "Excel 导出失败"), exception.Message);
        }
    }

    private IDisposable SuspendFollowRenderingForExport()
    {
        var shouldRestartTimer = _followTimer?.IsEnabled == true;
        _followTimer?.Stop();
        _isFollowRenderFrozen = true;
        return new FollowRenderFreezeScope(
            () =>
            {
                _isFollowRenderFrozen = false;
                if (shouldRestartTimer)
                {
                    _followTimer?.Start();
                }

                if (_pendingFollowRenderResult is not null)
                {
                    FlushPendingFollowRender();
                }
            });
    }

    private void FollowEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_isFollowing)
        {
            return;
        }

        EnsureFollowSettingsPopup();
        _followSettingsPopup!.IsOpen = !_followSettingsPopup.IsOpen;
    }

    private void EnsureFollowSettingsPopup()
    {
        if (_followSettingsPopup is not null)
        {
            return;
        }

        _followPopupPollIntervalBox = CreateFollowCombo(
            FollowPollIntervalBox,
            new (string Text, string Tag)[]
            {
                ("100 ms", "100"),
                ("200 ms", "200"),
                ("500 ms", "500"),
                ("1000 ms", "1000")
            });
        _followPopupWindowBox = CreateFollowCombo(
            FollowWindowBox,
            new (string Text, string Tag)[]
            {
                (T("Follow.Window.10Seconds", "10 秒"), "10"),
                (T("Follow.Window.30Seconds", "30 秒"), "30"),
                (T("Follow.Window.60Seconds", "60 秒"), "60"),
                (T("Follow.Window.5Minutes", "5 分钟"), "300"),
                (T("Follow.Window.All", "全量"), "0")
            });

        var startButton = new Button
        {
            Content = T("Follow.Start", "开始跟随"),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        startButton.Click += (_, _) =>
        {
            CopyComboSelection(_followPopupPollIntervalBox!, FollowPollIntervalBox);
            CopyComboSelection(_followPopupWindowBox!, FollowWindowBox);
            _followSettingsPopup!.IsOpen = false;
            StartFollow_Click(startButton, new RoutedEventArgs());
        };

        _followSettingsPopup = new Popup
        {
            PlacementTarget = StartFollowButton,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = T("Follow.Title", "实时跟随"),
                            FontWeight = FontWeights.SemiBold,
                            Margin = new Thickness(0, 0, 0, 8)
                        },
                        CreateLabeledFollowCombo(
                            T("Follow.Refresh", "刷新"),
                            _followPopupPollIntervalBox),
                        CreateLabeledFollowCombo(
                            T("Follow.Window", "窗口"),
                            _followPopupWindowBox),
                        startButton
                    }
                }
            }
        };
    }

    private static StackPanel CreateLabeledFollowCombo(string label, ComboBox comboBox)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8)
        };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Width = 38,
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(comboBox);
        return panel;
    }

    private static ComboBox CreateFollowCombo(
        ComboBox source,
        IReadOnlyList<(string Text, string Tag)> items)
    {
        var comboBox = new ComboBox
        {
            Width = 92,
            SelectedIndex = source.SelectedIndex
        };
        foreach (var item in items)
        {
            comboBox.Items.Add(new ComboBoxItem
            {
                Content = item.Text,
                Tag = item.Tag
            });
        }

        return comboBox;
    }

    private static void CopyComboSelection(ComboBox source, ComboBox target)
    {
        if (source.SelectedItem is not ComboBoxItem sourceItem)
        {
            return;
        }

        foreach (ComboBoxItem targetItem in target.Items)
        {
            if (Equals(targetItem.Tag, sourceItem.Tag))
            {
                target.SelectedItem = targetItem;
                return;
            }
        }
    }

    private async void StartFollow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _controller.ValidateFollowPrerequisites();
            if (_controller.Database is null ||
                _controller.LogPath is null)
            {
                return;
            }

            StopFollowSession(updateStatus: false);
            var sessionRevision = BeginFollowSession();
            var startupCancellation = _followStartupCancellation!;
            _isFollowing = true;
            _isFollowLatestActive = true;
            FollowStatusText.Text =
                T("Follow.Status.Loading", "实时跟随：正在加载现有日志");
            RefreshFollowAvailability();

            var selectedSignals = _controller.SelectedSignals.ToArray();
            var database = _controller.Database;
            var request = new LogParseRequest(
                _controller.LogPath,
                _controller.CsvTemplate);
            var liveSession = await Task.Run(
                () => new LiveChartLogSeriesSession(
                    database,
                    request,
                    selectedSignals),
                startupCancellation.Token);
            startupCancellation.Token.ThrowIfCancellationRequested();
            if (!_isFollowing || _followSessionRevision != sessionRevision)
            {
                return;
            }

            _liveSession = liveSession;
            var initialResult = await Task.Run(
                () => liveSession.LoadExistingAsync(startupCancellation.Token),
                startupCancellation.Token);
            if (!IsCurrentFollowSession(sessionRevision, liveSession))
            {
                return;
            }

            ChartWorkspace.StartLiveSources(
                initialResult.Sources,
                GetSelectedFollowWindow());
            _controller.SetGeneratedSources(initialResult.Sources);
            ShowGenerationSummary(new WorkspaceGenerationResult(
                initialResult.Sources,
                initialResult.ParseSummary,
                initialResult.DecodingSummary));

            var encoding = _controller.CsvTemplate is null
                ? Encoding.UTF8
                : new CsvEncodingDetector().Detect(_controller.LogPath).Encoding;
            var tailReader = new LogTailReader(
                _controller.LogPath,
                encoding,
                initialResult.TailPosition,
                initialResult.PendingTailBytes);
            _followController = new LogFollowController(_ =>
                tailReader.ReadNewLinesAsync());
            ConfigureFollowTimer();
            FollowStatusText.Text =
                T("Follow.Status.Waiting", "实时跟随：等待新数据");
            _followTimer!.Start();
        }
        catch (OperationCanceledException)
        {
            if (_isFollowing)
            {
                StopFollowSession(updateStatus: true);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or IOException or
            UnauthorizedAccessException or ArgumentException or InvalidDataException or
            DecoderFallbackException)
        {
            StopFollowSession(updateStatus: false);
            ShowBlockingError(
                T("Follow.StartFailed", "无法开始实时跟随"),
                exception.Message);
        }
        finally
        {
            RefreshFollowAvailability();
        }
    }

    private void PauseFollow_Click(object sender, RoutedEventArgs e)
    {
        PauseFollowReading();
    }

    private void ResumeFollow_Click(object sender, RoutedEventArgs e)
    {
        _followController?.Resume();
        _isFollowLatestActive = true;
        RenderCurrentFollowLatestWindow();
        ConfigureFollowTimer();
        _followTimer?.Start();
        FollowStatusText.Text =
            T("Follow.Status.Waiting", "实时跟随：等待新数据");
        RefreshFollowAvailability();
    }

    private void StopFollow_Click(object sender, RoutedEventArgs e)
    {
        StopFollowSession(updateStatus: true);
        RefreshFollowAvailability();
    }

    private void ResumeFollowLatest_Click(object sender, RoutedEventArgs e)
    {
        _followController?.Resume();
        _isFollowLatestActive = true;
        RenderCurrentFollowLatestWindow();
        ConfigureFollowTimer();
        _followTimer?.Start();
        FollowStatusText.Text =
            T("Follow.Status.Waiting", "实时跟随：等待新数据");
        RefreshFollowAvailability();
    }

    private void ChartWorkspace_UserViewportChanged(object? sender, EventArgs e)
    {
        if (_onlineChartMode)
        {
            _onlineFollowLatest = false;
            ResumeOnlineChartButton.Visibility = Visibility.Visible;
            return;
        }
        if (!_isFollowing || !_isFollowLatestActive)
        {
            return;
        }

        PauseFollowLatestForUserView();
    }

    private void ConfigureFollowTimer()
    {
        _followTimer ??= new DispatcherTimer();
        _followTimer.Stop();
        _followTimer.Interval = GetSelectedPollInterval();
        _followTimer.Tick -= FollowTimer_Tick;
        _followTimer.Tick += FollowTimer_Tick;
    }

    private async void FollowTimer_Tick(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _isFollowTickRunning, 1) == 1)
        {
            return;
        }

        try
        {
            if (_followController is null ||
                _liveSession is null)
            {
                return;
            }

            var poll = await _followController.PollOnceAsync();
            if (poll.SkippedBecauseBusy || poll.SkippedBecausePaused)
            {
                return;
            }

            if (poll.ReadResult is null)
            {
                RefreshFollowAvailability();
                return;
            }

            if (poll.ReadResult.IsTruncated)
            {
                HandleTruncatedFollowRead(
                    poll.ReadResult.Message ??
                    T(
                        "Follow.FileReplaced",
                        "日志文件可能已被替换或覆盖，需要重新开始跟随。"));
                return;
            }

            if (poll.ReadResult.Lines.Count == 0)
            {
                FollowStatusText.Text =
                    T("Follow.Status.Waiting", "实时跟随：等待新数据");
                RefreshFollowAvailability();
                return;
            }

            var lines = poll.ReadResult.Lines.ToArray();
            var session = _liveSession;
            var followWindow = GetSelectedFollowWindow();
            var result = await Task.Run(() => session.AppendLines(lines, followWindow));
            if (!_isFollowing || !ReferenceEquals(session, _liveSession))
            {
                return;
            }

            QueueFollowRender(result, session, followWindow, _isFollowLatestActive);

            FollowStatusText.Text = _isFollowLatestActive
                ? F(
                    "Follow.Status.AddedFormat",
                    "实时跟随：新增 {0:N0} 行，累计 {1:N0} 行",
                    poll.ReadResult.Lines.Count,
                    result.ParseSummary.TotalLines)
                : F(
                    "Follow.Status.AddedPausedFormat",
                    "实时跟随：新增 {0:N0} 行，自动跟随最新已暂停",
                    poll.ReadResult.Lines.Count);
            RefreshFollowAvailability();
        }
        finally
        {
            Interlocked.Exchange(ref _isFollowTickRunning, 0);
        }
    }

    private void QueueFollowRender(
        ChartLogSeriesLoadResult result,
        LiveChartLogSeriesSession session,
        TimeSpan? followWindow,
        bool followLatestActive)
    {
        if (_isFollowRenderFrozen || !followLatestActive)
        {
            _deferredFollowRenderResult = result;
            _deferredFollowRenderSession = session;
            _deferredFollowRenderWindow = followWindow;
            _deferredFollowRenderLatestActive = followLatestActive;
            return;
        }

        _pendingFollowRenderResult = result;
        _pendingFollowRenderSession = session;
        _pendingFollowRenderWindow = followWindow;
        _pendingFollowRenderLatestActive = followLatestActive;

        if (_isFollowRenderScheduled)
        {
            return;
        }

        _isFollowRenderScheduled = true;
        Dispatcher.BeginInvoke(
            FlushPendingFollowRender,
            DispatcherPriority.ContextIdle);
    }

    private void FlushPendingFollowRender()
    {
        _isFollowRenderScheduled = false;
        if (_isFollowRenderFrozen)
        {
            return;
        }

        var result = _pendingFollowRenderResult;
        var session = _pendingFollowRenderSession;
        var followWindow = _pendingFollowRenderWindow;
        var followLatestActive = _pendingFollowRenderLatestActive;
        _pendingFollowRenderResult = null;
        _pendingFollowRenderSession = null;
        _pendingFollowRenderWindow = null;

        if (result is null ||
            !_isFollowing ||
            !ReferenceEquals(session, _liveSession))
        {
            return;
        }

        if (!followLatestActive)
        {
            _deferredFollowRenderResult = result;
            _deferredFollowRenderSession = session;
            _deferredFollowRenderWindow = followWindow;
            _deferredFollowRenderLatestActive = followLatestActive;
            return;
        }

        ChartWorkspace.UpdateLiveSources(
            result.Sources,
            followWindow,
            followLatestActive);

        ShowGenerationSummary(new WorkspaceGenerationResult(
            result.Sources,
            result.ParseSummary,
            result.DecodingSummary));
        RefreshFollowAvailability();
    }

    private void StopFollowSession(bool updateStatus)
    {
        if (_isFollowing && _liveSession is not null)
        {
            _controller.SetGeneratedSources(
                _liveSession.BuildCurrentResult(displayWindow: null).Sources);
        }

        _followSessionRevision++;
        _followStartupCancellation?.Cancel();
        _followStartupCancellation = null;
        _followTimer?.Stop();
        _followController?.Stop();
        _followController = null;
        _liveSession = null;
        _pendingFollowRenderResult = null;
        _pendingFollowRenderSession = null;
        _pendingFollowRenderWindow = null;
        _deferredFollowRenderResult = null;
        _deferredFollowRenderSession = null;
        _deferredFollowRenderWindow = null;
        _deferredFollowRenderLatestActive = false;
        _isFollowRenderScheduled = false;
        _isFollowRenderFrozen = false;
        _isFollowing = false;
        _isFollowLatestActive = true;
        if (updateStatus)
        {
            FollowStatusText.Text =
                T("Follow.Status.Stopped", "实时跟随：已停止");
        }
    }

    private void HandleTruncatedFollowRead(string message)
    {
        StopFollowSession(updateStatus: false);
        FollowStatusText.Text =
            F("Follow.Status.MessageFormat", "实时跟随：{0}", message);
        RefreshFollowAvailability();
    }

    private long BeginFollowSession()
    {
        _followSessionRevision++;
        _followStartupCancellation?.Cancel();
        _followStartupCancellation = new CancellationTokenSource();
        return _followSessionRevision;
    }

    private bool IsCurrentFollowSession(
        long sessionRevision,
        LiveChartLogSeriesSession session) =>
        _isFollowing &&
        _followSessionRevision == sessionRevision &&
        ReferenceEquals(_liveSession, session);

    private void PauseFollowReading()
    {
        _followController?.Pause();
        _followTimer?.Stop();
        _isFollowLatestActive = false;
        DeferPendingFollowRender();
        RenderCurrentFollowFullRange();
        FollowStatusText.Text =
            T("Follow.Status.Paused", "实时跟随：已暂停");
        RefreshFollowAvailability();
    }

    private void PauseFollowLatestForUserView()
    {
        _isFollowLatestActive = false;
        DeferPendingFollowRender();
        RenderCurrentFollowFullRange();
        FollowStatusText.Text =
            T("Follow.Status.LatestPaused", "实时跟随：自动跟随最新已暂停");
        RefreshFollowAvailability();
    }

    private void RenderCurrentFollowFullRange()
    {
        if (_liveSession is null)
        {
            return;
        }

        var result = _liveSession.BuildCurrentResult(displayWindow: null);
        _deferredFollowRenderResult = result;
        _deferredFollowRenderSession = _liveSession;
        ChartWorkspace.UpdateLiveSources(
            result.Sources,
            window: null,
            followLatestActive: false);
        ShowGenerationSummary(new WorkspaceGenerationResult(
            result.Sources,
            result.ParseSummary,
            result.DecodingSummary));
    }

    private void RenderCurrentFollowLatestWindow()
    {
        var followWindow = GetSelectedFollowWindow();
        ChartLogSeriesLoadResult? result = null;
        if (_liveSession is not null)
        {
            result = _liveSession.BuildCurrentResult(followWindow);
        }
        else if (_deferredFollowRenderResult is not null &&
            ReferenceEquals(_deferredFollowRenderSession, _liveSession))
        {
            result = _deferredFollowRenderResult;
        }

        _deferredFollowRenderResult = null;
        _deferredFollowRenderSession = null;
        _deferredFollowRenderWindow = null;
        _deferredFollowRenderLatestActive = false;
        if (result is null)
        {
            ChartWorkspace.ApplyFollowLatestWindow(followWindow);
            return;
        }

        ChartWorkspace.UpdateLiveSources(
            result.Sources,
            followWindow,
            followLatestActive: true);
        ShowGenerationSummary(new WorkspaceGenerationResult(
            result.Sources,
            result.ParseSummary,
            result.DecodingSummary));
    }

    private void DeferPendingFollowRender()
    {
        if (_pendingFollowRenderResult is not null)
        {
            _deferredFollowRenderResult = _pendingFollowRenderResult;
            _deferredFollowRenderSession = _pendingFollowRenderSession;
            _deferredFollowRenderWindow = _pendingFollowRenderWindow;
            _deferredFollowRenderLatestActive = _pendingFollowRenderLatestActive;
        }

        _pendingFollowRenderResult = null;
        _pendingFollowRenderSession = null;
        _pendingFollowRenderWindow = null;
        _pendingFollowRenderLatestActive = false;
    }

    private TimeSpan GetSelectedPollInterval()
    {
        if (FollowPollIntervalBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out var milliseconds) &&
            milliseconds > 0)
        {
            return TimeSpan.FromMilliseconds(milliseconds);
        }

        return LogFollowOptions.Default.PollInterval;
    }

    private TimeSpan? GetSelectedFollowWindow()
    {
        if (FollowWindowBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out var seconds))
        {
            return seconds <= 0 ? null : TimeSpan.FromSeconds(seconds);
        }

        return LogFollowOptions.Default.FollowWindow;
    }

    private void SignalSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _controller.ApplySearch(SignalSearchBox.Text);
        RefreshSignalTree();
    }

    private void SignalSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (_isFollowing)
        {
            RefreshSignalTree();
            return;
        }

        _controller.NotifySignalSelectionChanged();
        if (_onlineChartPump is not null && _controller.Database is { } database)
            _ = UpdateOnlineChartSelectionAsync(database);
        if (_controller.ShowOnlySelectedSignals)
        {
            RefreshSignalTree();
        }
        else
        {
            RefreshSelectionCount();
        }

        RefreshFollowAvailability();
    }

    private void LanguageButton_Click(object sender, RoutedEventArgs e)
    {
        if (LanguageButton.ContextMenu is null)
        {
            return;
        }

        LanguageButton.ContextMenu.PlacementTarget = LanguageButton;
        LanguageButton.ContextMenu.IsOpen = true;
    }

    private void LanguageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string cultureName } ||
            !AppLanguageExtensions.TryParse(cultureName, out var language))
        {
            return;
        }

        try
        {
            LocalizationRuntime.ChangeLanguage(language);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                exception.Message,
                _localization?.GetString(LocalizationKeys.DialogWarningTitle) ?? "Warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        UpdateLanguageMenuChecks();
    }

    private void Localization_CultureChanged(object? sender, EventArgs e)
    {
        UpdateLanguageMenuChecks();
        RefreshLocalizedText();
    }

    private void UpdateLanguageMenuChecks()
    {
        if (_localization is null)
        {
            return;
        }

        ChineseLanguageMenuItem.IsChecked =
            _localization.CurrentLanguage == AppLanguage.SimplifiedChinese;
        EnglishLanguageMenuItem.IsChecked =
            _localization.CurrentLanguage == AppLanguage.English;
    }

    private void RefreshLocalizedText()
    {
        OnlineChartButton.Content = _onlineChartMode
            ? T("Online.Chart.Stop", "返回离线")
            : T("Online.Chart.Start", "在线曲线");
        if (_followSettingsPopup is not null)
        {
            _followSettingsPopup.IsOpen = false;
            _followSettingsPopup = null;
            _followPopupPollIntervalBox = null;
            _followPopupWindowBox = null;
        }
        ChartWorkspace.RefreshLocalizedText();
        foreach (var message in _controller.Messages)
        {
            message.RefreshLocalizedText();
            foreach (var signal in message.Signals)
            {
                signal.RefreshLocalizedText();
            }
        }
        RefreshSelectionCount();
        RefreshFileStatus();
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        RefreshFollowAvailability();
    }

    private void OnlySelectedSignals_Changed(object sender, RoutedEventArgs e)
    {
        _controller.SetShowOnlySelectedSignals(OnlySelectedSignalsCheckBox.IsChecked == true);
        RefreshSignalTree();
    }

    private void SignalSortModeComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (SignalSortModeComboBox.SelectedItem is not ComboBoxItem item ||
            !Enum.TryParse<SignalTreeSortMode>(item.Tag?.ToString(), out var sortMode))
        {
            return;
        }

        _controller.SetSignalSortMode(sortMode);
        RefreshSignalTree();
    }

    private void ClearSignalSearch_Click(object sender, RoutedEventArgs e)
    {
        SignalSearchBox.Clear();
        _controller.ApplySearch(string.Empty);
        RefreshSignalTree();
    }

    private void CollapseSignalPanel_Click(object sender, RoutedEventArgs e)
    {
        if (SignalPanelColumn.ActualWidth > 40)
        {
            _expandedSignalPanelWidth = SignalPanelColumn.Width;
        }

        _controller.SetSignalPanelCollapsed(true);
        SignalPanelContent.Visibility = Visibility.Collapsed;
        SignalPanelCollapsedRail.Visibility = Visibility.Visible;
        SignalPanelSplitter.Visibility = Visibility.Collapsed;
        SignalPanelColumn.Width = new GridLength(34);
    }

    private void ExpandSignalPanel_Click(object sender, RoutedEventArgs e)
    {
        _controller.SetSignalPanelCollapsed(false);
        SignalPanelCollapsedRail.Visibility = Visibility.Collapsed;
        SignalPanelContent.Visibility = Visibility.Visible;
        SignalPanelSplitter.Visibility = Visibility.Visible;
        SignalPanelColumn.Width = _expandedSignalPanelWidth;
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _controller.ClearSelection();
        RefreshSignalTree();
        RefreshSelectionCount();
    }

    private void ValidateCsvTemplate_Click(object sender, RoutedEventArgs e) =>
        StartCsvTemplateResolution();

    private void CancelCsvTemplateValidation_Click(object sender, RoutedEventArgs e)
    {
        _csvTemplateDiscoveryRunId++;
        _csvTemplateDiscoveryService.Cancel();
        _csvTemplateMatchService.Cancel();
        if (_controller.IsCsvTemplateResolutionBusy)
        {
            _controller.CancelCsvTemplateDiscovery();
            RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        }
    }

    private void ChangeCsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.LogPath is null ||
            !_controller.RequiresCsvTemplateMatch)
        {
            return;
        }

        if (!TrySelectTemplate(out var template, out var templatePath) ||
            template is null ||
            templatePath is null)
        {
            return;
        }

        _csvTemplateDiscoveryRunId++;
        _csvTemplateDiscoveryService.Cancel();
        _controller.ApplyManualCsvTemplate(template, templatePath);
        ClearOfflineChartSources();
        RefreshFileStatus();
        StartCsvTemplateValidation();
    }

    private void CsvTemplateMatchDetails_Click(
        object sender,
        RoutedEventArgs e)
    {
        var candidates = _controller.CsvTemplateDiscovery.Candidates;
        if (candidates.Count == 0)
        {
            return;
        }

        new CsvTemplateMatchDetailsWindow(candidates)
        {
            Owner = this
        }.ShowDialog();
    }

    private async Task ImportFilesAsync(IEnumerable<string> filePaths)
    {
        if (_isGenerating || _isFollowing)
        {
            DiagnosticSummaryText.Text = _isFollowing
                ? T(
                    "Import.BlockedFollowing",
                    "正在实时跟随，请先停止跟随后再导入文件。")
                : T(
                    "Import.BlockedGenerating",
                    "正在生成曲线，暂不能导入文件。");
            return;
        }

        var result = await _importCoordinator.ImportAsync(filePaths);
        if (result.IsCanceled)
        {
            DiagnosticSummaryText.Text =
                result.ErrorMessage ?? T("Status.Canceled", "已取消。");
            return;
        }

        if (!result.IsSuccess)
        {
            ShowBlockingError(
                T("Import.FailedTitle", "导入失败"),
                result.ErrorMessage ?? T("Import.Failed", "文件导入失败。"));
            return;
        }

        RefreshSignalTree();
        DatabaseSummaryText.Text = _controller.Database is null
            ? T("Import.DbcNotLoaded", "DBC 尚未加载")
            : F(
                "Import.DbcSummaryFormat",
                "{0} 个报文 · {1} 个信号",
                _controller.Messages.Count,
                _controller.Messages.Sum(message => message.Signals.Count));
        ClearOfflineChartSources();
        if (_onlineChartPump is not null && _controller.Database is { } database)
            _ = UpdateOnlineChartSelectionAsync(database);
        GenerationProgressBar.Value = 0;
        ProgressDetailText.Text = T(
            "Main.Progress.Initial",
            "0%    0 行    0 B / 0 B");
        DiagnosticSummaryText.Text = result.WarningCount == 0
            ? T("Import.Completed", "文件导入完成，等待生成曲线。")
            : F(
                "Import.CompletedWithWarningsFormat",
                "文件导入完成，DBC 包含 {0} 个警告。",
                result.WarningCount);
        if (_controller.RecordingSetSummary is { } recording)
        {
            DiagnosticSummaryText.Text += " " + F(
                "Import.RecordingSetVerifiedFormat",
                "已核验 {0} 卷、{1:N0} 帧；{2:N0} 帧无设备时间，不参与曲线。",
                recording.VolumeCount, recording.FrameCount,
                recording.FramesWithoutDeviceTime);
            if (recording.TimedSegmentCount > 1)
                DiagnosticSummaryText.Text += " " + T(
                    "Import.RecordingSetMultipleTimelines",
                    "记录包含多个不可比较的时间域或纪元，暂不能在同一图表生成曲线。");
        }
        RefreshFileStatus();
        StartCsvTemplateResolution();
    }

    private void MainWindow_PreviewDragEnter(object sender, DragEventArgs e) =>
        UpdateDragOverlay(e);

    private void MainWindow_PreviewDragOver(object sender, DragEventArgs e) =>
        UpdateDragOverlay(e);

    private void MainWindow_PreviewDragLeave(object sender, DragEventArgs e) =>
        DragImportOverlay.Visibility = Visibility.Collapsed;

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        DragImportOverlay.Visibility = Visibility.Collapsed;
        if (_isGenerating || _isFollowing)
        {
            return;
        }

        if (!TryGetDroppedFiles(e, out var files))
        {
            return;
        }

        await ImportFromDropAsync(files);
    }

    private Task ImportFromFileButtonAsync(IEnumerable<string> filePaths) =>
        ImportFilesAsync(filePaths);

    private Task ImportFromDropAsync(IEnumerable<string> filePaths) =>
        ImportFilesAsync(filePaths);

    private void UpdateDragOverlay(DragEventArgs e)
    {
        if (_isGenerating || _isFollowing)
        {
            e.Effects = DragDropEffects.None;
            DragImportStatusText.Text = _isFollowing
                ? T(
                    "Import.BlockedFollowing",
                    "正在实时跟随，请先停止跟随后再导入文件。")
                : T(
                    "Import.BlockedGenerating",
                    "正在生成曲线，暂不能导入文件。");
            DragImportFileListText.Text = string.Empty;
            DragImportOverlay.Visibility = Visibility.Visible;
            e.Handled = true;
            return;
        }

        if (!TryGetDroppedFiles(e, out var files))
        {
            e.Effects = DragDropEffects.None;
            DragImportOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        var preflight = WorkspaceImportPreflight.Analyze(files);
        DragImportStatusText.Text = preflight.IsAccepted
            ? T("Import.DropReady", "释放以导入文件")
            : T("Import.DropRejected", "无法导入这些文件");
        DragImportFileListText.Text = preflight.IsAccepted
            ? FormatDragImportFileList(preflight)
            : string.Join(Environment.NewLine, preflight.Errors);
        DragImportOverlay.Visibility = Visibility.Visible;
        e.Effects = preflight.IsAccepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static bool TryGetDroppedFiles(DragEventArgs e, out string[] files)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
        {
            files = droppedFiles;
            return true;
        }

        files = Array.Empty<string>();
        return false;
    }

    public bool TrySelectTemplate(
        out CsvTemplate? template,
        out string? templatePath)
    {
        var dialog = new CsvTemplateSelectionWindow(_templateLibrary)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true ||
            dialog.SelectedTemplate is null ||
            dialog.SelectedTemplatePath is null)
        {
            template = null;
            templatePath = null;
            return false;
        }

        template = dialog.SelectedTemplate;
        templatePath = dialog.SelectedTemplatePath;
        return true;
    }

    public bool ConfirmReplacement(IReadOnlyList<string> replacementItems)
    {
        var message = F(
            "Import.ConfirmFormat",
            "将替换当前已加载的文件：{0}{1}{0}是否继续？",
            Environment.NewLine,
            string.Join(Environment.NewLine, replacementItems));
        return MessageBox.Show(
            this,
            message,
            T("Import.ConfirmTitle", "确认替换"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private void StartCsvTemplateValidation()
    {
        if (!_controller.RequiresCsvTemplateMatch)
        {
            _csvTemplateMatchService.Cancel();
            _controller.ResetCsvTemplateMatch();
            RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
            return;
        }

        _csvTemplateMatchService.StartIfNeeded();
    }

    private void StartCsvTemplateResolution()
    {
        if (!_controller.RequiresCsvTemplateMatch)
        {
            _csvTemplateDiscoveryRunId++;
            _csvTemplateDiscoveryService.Cancel();
            StartCsvTemplateValidation();
            return;
        }

        if (_controller.CsvTemplate is null)
        {
            StartCsvTemplateDiscovery();
        }
        else
        {
            StartCsvTemplateValidation();
        }
    }

    private async void StartCsvTemplateDiscovery()
    {
        if (!_controller.RequiresCsvTemplateMatch ||
            _controller.LogPath is null)
        {
            return;
        }

        _csvTemplateMatchService.Cancel();
        var runId = ++_csvTemplateDiscoveryRunId;
        var workspaceRevision = _controller.WorkspaceRevision;
        var csvPath = _controller.LogPath;
        _controller.BeginCsvTemplateDiscovery();
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);

        var progress = new Progress<CsvTemplateDiscoveryProgress>(value =>
        {
            if (runId != _csvTemplateDiscoveryRunId ||
                workspaceRevision != _controller.WorkspaceRevision)
            {
                return;
            }

            CsvMatchStatusText.Text = F(
                "CsvDiscovery.SearchingProgressFormat",
                "正在寻找匹配模板：{0}（{1}/{2}）",
                value.CurrentTemplateName ??
                    T("CsvDiscovery.Preparing", "准备模板列表"),
                value.CompletedCandidates,
                value.TotalCandidates);
        });
        var result = await _csvTemplateDiscoveryService.DiscoverAsync(
            csvPath,
            progress);
        if (runId != _csvTemplateDiscoveryRunId ||
            workspaceRevision != _controller.WorkspaceRevision)
        {
            return;
        }

        if (!_controller.ApplyCsvTemplateDiscoveryResult(
                result,
                workspaceRevision))
        {
            return;
        }

        if (result.Status == CsvTemplateDiscoveryStatus.ChoiceRequired)
        {
            var dialog = new CsvTemplateCandidateSelectionWindow(
                result.TiedCandidates)
            {
                Owner = this
            };
            if (dialog.ShowDialog() == true &&
                dialog.SelectedCandidate is not null)
            {
                var selectedResult = new CsvTemplateDiscoveryResult(
                    CsvTemplateDiscoveryStatus.Matched,
                    dialog.SelectedCandidate,
                    Array.Empty<CsvTemplateCandidateResult>(),
                    result.Candidates);
                _controller.ApplyCsvTemplateDiscoveryResult(
                    selectedResult,
                    workspaceRevision);
            }
            else
            {
                _controller.CancelCsvTemplateDiscovery();
            }
        }
        else if (result.Status == CsvTemplateDiscoveryStatus.NoMatch)
        {
            var firstFailure = result.Candidates.FirstOrDefault();
            DiagnosticSummaryText.Text = firstFailure is null
                ? T(
                    "CsvDiscovery.NoMatch",
                    "未找到匹配模板，请更换或编辑模板。")
                : F(
                    "CsvDiscovery.NoMatchReasonFormat",
                    "未找到匹配模板：{0}",
                    CsvTemplateCandidateText.FormatFailure(firstFailure));
        }

        RefreshFileStatus();
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
    }

    private void RefreshCsvMatchStatus(CsvTemplateMatchResult result)
    {
        RefreshFileStatus();
        var discovery = _controller.CsvTemplateDiscovery;
        if (_controller.RequiresCsvTemplateMatch &&
            discovery.Status != CsvTemplateDiscoveryStatus.Idle &&
            discovery.Status != CsvTemplateDiscoveryStatus.Matched)
        {
            RefreshCsvDiscoveryStatus(discovery);
            return;
        }

        if (discovery.Status == CsvTemplateDiscoveryStatus.Matched &&
            discovery.SelectedCandidate is not null &&
            result.Status == CsvTemplateMatchStatus.Passed)
        {
            CsvMatchStatusText.Foreground =
                new SolidColorBrush(Color.FromRgb(22, 163, 74));
            CsvMatchStatusText.Text = F(
                "CsvDiscovery.MatchedFormat",
                "已自动匹配：{0}（{1:P1}，{2:N0} 行）",
                discovery.SelectedCandidate.TemplateName,
                result.SuccessRate,
                result.CandidateRows);
            RefreshCsvMatchButtons(
                canValidate: true,
                canCancel: false,
                canChange: true,
                canEdit: true);
            return;
        }

        CsvMatchStatusText.Foreground = result.Status == CsvTemplateMatchStatus.Failed
            ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
            : new SolidColorBrush(Color.FromRgb(100, 116, 139));
        CsvMatchStatusText.Text = result.Status switch
        {
            CsvTemplateMatchStatus.NotValidated => _controller.RequiresCsvTemplateMatch
                ? T("CsvMatch.NotValidated", "CSV 模板匹配：未验证")
                : T("CsvMatch.NotApplicable", "CSV 模板匹配：不适用"),
            CsvTemplateMatchStatus.Validating =>
                T("CsvMatch.Validating", "CSV 模板匹配：验证中..."),
            CsvTemplateMatchStatus.Passed =>
                F("CsvMatch.PassedFormat", "CSV 模板匹配：通过（{0:P1}，{1:N0} 行）",
                    result.SuccessRate, result.CandidateRows),
            CsvTemplateMatchStatus.Failed =>
                F("CsvMatch.FailedFormat", "CSV 模板匹配：失败（{0:P1}，{1}）",
                    result.SuccessRate, FirstIssue(result)),
            CsvTemplateMatchStatus.Canceled =>
                T("CsvMatch.Canceled", "CSV 模板匹配：已取消"),
            _ => T("CsvMatch.Unknown", "CSV 模板匹配：未知")
        };

        if (result.Status == CsvTemplateMatchStatus.Validating)
        {
            CsvMatchStatusText.Text =
                T("CsvMatch.ValidatingProgress", "CSV 模板匹配：验证中... 0 / 1,000 行");
        }

        var requiresCsv = _controller.RequiresCsvTemplateMatch;
        RefreshCsvMatchButtons(
            canValidate: requiresCsv,
            canCancel: result.Status == CsvTemplateMatchStatus.Validating,
            canChange: requiresCsv,
            canEdit: requiresCsv);
    }

    private void RefreshCsvDiscoveryStatus(CsvTemplateDiscoveryResult result)
    {
        CsvMatchStatusText.Foreground =
            result.Status == CsvTemplateDiscoveryStatus.NoMatch
                ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
                : new SolidColorBrush(Color.FromRgb(100, 116, 139));
        CsvMatchStatusText.Text = result.Status switch
        {
            CsvTemplateDiscoveryStatus.Searching =>
                T("CsvDiscovery.Searching", "正在寻找匹配模板..."),
            CsvTemplateDiscoveryStatus.ChoiceRequired =>
                T("CsvDiscovery.ChoiceRequired", "发现多个同分模板，请选择。"),
            CsvTemplateDiscoveryStatus.NoMatch =>
                T("CsvDiscovery.NoMatch", "未找到匹配模板，请更换或编辑模板。"),
            CsvTemplateDiscoveryStatus.Canceled =>
                T("CsvDiscovery.Canceled", "模板自动匹配已取消。"),
            _ => T("CsvMatch.NotValidated", "CSV 模板匹配：未验证")
        };

        var isSearching =
            result.Status == CsvTemplateDiscoveryStatus.Searching;
        RefreshCsvMatchButtons(
            canValidate: !isSearching,
            canCancel: isSearching,
            canChange: !isSearching,
            canEdit: !isSearching);
    }

    private void RefreshCsvMatchButtons(
        bool canValidate,
        bool canCancel,
        bool canChange,
        bool canEdit)
    {
        var canInteract = !_isGenerating && !_isFollowing;
        ValidateCsvTemplateButton.IsEnabled = canInteract && canValidate;
        CancelCsvTemplateValidationButton.IsEnabled = canInteract && canCancel;
        ChangeCsvTemplateButton.IsEnabled = canInteract && canChange;
        EditCsvTemplateButton.IsEnabled = canInteract && canEdit;
        CsvTemplateMatchDetailsButton.IsEnabled =
            canInteract &&
            _controller.CsvTemplateDiscovery.Candidates.Count > 0;
        CsvTemplateButton.IsEnabled = !_isGenerating && !_isFollowing;
        RefreshGenerateAvailability();
        RefreshFollowAvailability();
    }

    private string FirstIssue(CsvTemplateMatchResult result) =>
        result.Issues.Count == 0
            ? T("CsvMatch.NoIssue", "没有错误摘要")
            : $"{result.Issues[0].FieldName}: {result.Issues[0].Message}";

    private static string FormatDragImportFileList(WorkspaceImportPreflightResult result) =>
        string.Join(
            Environment.NewLine,
            result.Candidates.Select(candidate =>
                $"{FormatImportFileType(candidate.FileType)}：{candidate.DisplayName}"));

    private static string FormatImportFileType(WorkspaceImportFileType fileType) =>
        fileType switch
        {
            WorkspaceImportFileType.Database => "DBC",
            WorkspaceImportFileType.Log => LocalizationRuntime.GetStringOrFallback(
                "Import.FileType.Log",
                "日志"),
            _ => LocalizationRuntime.GetStringOrFallback(
                "Import.FileType.Unsupported",
                "不支持")
        };

    private void RefreshSignalTree()
    {
        SignalTree.ItemsSource = null;
        SignalTree.ItemsSource = _controller.VisibleMessages;
        RefreshSelectionCount();
    }

    private void RefreshSelectionCount() =>
        SelectedSignalCountText.Text = F(
            "SignalPanel.SelectedFormat",
            "已选 {0}",
            _controller.SelectedSignals.Count);

    private void RefreshFileStatus()
    {
        var database = _controller.DatabasePath is null
            ? T("Common.NotSelected", "尚未选择")
            : Path.GetFileName(_controller.DatabasePath);
        var log = _controller.LogPath is null
            ? T("Common.NotSelected", "尚未选择")
            : Path.GetFileName(_controller.LogPath);
        FileStatusText.ToolTip = null;
        if (_controller.LogPath is not null &&
            Path.GetExtension(_controller.LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase) &&
            new CsvEncodingDetector().TryGetCached(_controller.LogPath, out var detection) &&
            detection is not null)
        {
            log = $"{log} ({detection.DisplayName})";
            FileStatusText.ToolTip = detection.AmbiguousCandidates.Count == 0
                ? detection.Reason
                : $"{detection.Reason} {string.Join(", ", detection.AmbiguousCandidates)}";
        }
        var template = _controller.CsvTemplatePath is null
            ? T("Common.NotApplicable", "不适用")
            : Path.GetFileName(_controller.CsvTemplatePath);
        FileStatusText.Text = F(
            "Main.Status.FileFormat",
            "DBC: {0}    日志: {1}    模板: {2}",
            database,
            log,
            template);
    }

    private void UpdateProgress(LogParseProgress progress)
    {
        GenerationProgressBar.Value = progress.Percent;
        DiagnosticSummaryText.Text = progress.Stage;
        ProgressDetailText.Text = F(
            "Progress.DetailFormat",
            "{0:F1}%    {1:N0} 行    {2} / {3}",
            progress.Percent,
            progress.ProcessedLines,
            FormatBytes(progress.ProcessedBytes),
            FormatBytes(progress.TotalBytes));
    }

    private void ShowGenerationSummary(WorkspaceGenerationResult result)
    {
        var parse = result.ParseSummary;
        var decoding = result.DecodingSummary;
        DiagnosticSummaryText.Text = F(
            "Generation.SummaryFormat",
            "Classic {0:N0}    CAN FD {1:N0}    错误行 {2:N0}    协议不匹配 {3:N0}    兼容匹配 {4:N0}    跳过 {5:N0}    远程帧 {6:N0}    错误帧 {7:N0}    时间警告 {8:N0}    时间校正 {12:N0}    未知 ID {9:N0}    解码失败 {10:N0}    未出现信号 {11:N0}",
            parse.ClassicDataFrames,
            parse.CanFdDataFrames,
            parse.ErrorLines,
            decoding.ProtocolMismatchFrameCount,
            decoding.CompatibleProtocolMatchCount,
            parse.IgnoredLines + parse.RemoteFrames,
            parse.RemoteFrames,
            parse.ErrorFrames,
            parse.TimestampRegressions,
            decoding.UnknownFrameCount,
            decoding.DecodeFailureCount,
            decoding.MissingSignals.Count,
            parse.CorrectedTimestampAnomalies);
        DiagnosticSummaryText.ToolTip = F(
            "Generation.CanFdDetailsFormat",
            "CAN FD：{0:N0}\nBRS：{1:N0}\nESI：{2:N0}",
            parse.CanFdDataFrames,
            parse.CanFdBitRateSwitchFrames,
            parse.CanFdErrorStateIndicatorFrames);
    }

    private void SetGeneratingState(bool isGenerating)
    {
        _isGenerating = isGenerating;
        OpenDbcButton.IsEnabled = !isGenerating;
        OpenLogButton.IsEnabled = !isGenerating;
        SignalPanelContent.IsEnabled = !isGenerating;
        SignalPanelCollapsedRail.IsEnabled = !isGenerating;
        CancelGenerationButton.IsEnabled = isGenerating;
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        RefreshExportAvailability();
        RefreshFollowAvailability();
    }

    private void RefreshGenerateAvailability()
    {
        GenerateChartButton.IsEnabled = !_isGenerating &&
            !_isFollowing &&
            (!_controller.RequiresCsvTemplateMatch ||
                _controller.CsvTemplateMatch.Status == CsvTemplateMatchStatus.Passed);
    }

    private void RefreshExportAvailability()
    {
        ExportPngButton.IsEnabled =
            !_isGenerating && ChartWorkspace.HasVisibleSeries;
        ExportExcelButton.IsEnabled =
            !_isGenerating &&
            !_isFollowing &&
            _controller.HasGeneratedResult &&
            _controller.GeneratedSources.Count > 0;
    }

    private void RefreshFollowAvailability()
    {
        var canStart = !_isGenerating &&
            !_isFollowing &&
            _controller.Database is not null &&
            _controller.LogPath is not null &&
            _controller.SelectedSignals.Count > 0 &&
            (!_controller.RequiresCsvTemplateMatch ||
                _controller.CsvTemplateMatch.Status == CsvTemplateMatchStatus.Passed);
        var isPaused = _followController?.Status == LogFollowStatus.Paused;

        StartFollowButton.IsEnabled = canStart;
        StartFollowButton.Visibility = _isFollowing ? Visibility.Collapsed : Visibility.Visible;
        FollowCompactStateBadge.Visibility = _isFollowing ? Visibility.Collapsed : Visibility.Visible;
        FollowActivePanel.Visibility = _isFollowing ? Visibility.Visible : Visibility.Collapsed;
        PauseFollowButton.IsEnabled = _isFollowing && !isPaused;
        ResumeFollowButton.IsEnabled = _isFollowing && isPaused;
        StopFollowButton.IsEnabled = _isFollowing;
        ResumeFollowLatestButton.IsEnabled = _isFollowing && !_isFollowLatestActive;
        FollowPollIntervalBox.IsEnabled = !_isFollowing;
        FollowWindowBox.IsEnabled = true;
        SignalPanelContent.IsEnabled = !_isGenerating && !_isFollowing;
        SignalPanelCollapsedRail.IsEnabled = !_isGenerating && !_isFollowing;
        RefreshFollowStateBadge(isPaused == true);
        RefreshExportAvailability();
    }

    private void RefreshFollowStateBadge(bool isPaused)
    {
        if (!_isFollowing)
        {
            FollowStateBadgeText.Text = T("Follow.Badge.Stopped", "未跟随");
            FollowCompactStateBadgeText.Text = T("Follow.Badge.Stopped", "未跟随");
            ApplyFollowStateBadgeColors(
                Color.FromRgb(226, 232, 240),
                Color.FromRgb(203, 213, 225),
                Color.FromRgb(51, 65, 85));
            return;
        }

        if (isPaused || !_isFollowLatestActive)
        {
            FollowStateBadgeText.Text = T("Follow.Badge.Paused", "已暂停");
            FollowCompactStateBadgeText.Text = T("Follow.Badge.Paused", "已暂停");
            ApplyFollowStateBadgeColors(
                Color.FromRgb(254, 243, 199),
                Color.FromRgb(245, 158, 11),
                Color.FromRgb(146, 64, 14));
            return;
        }

        FollowStateBadgeText.Text = T("Follow.Badge.Active", "跟随中");
        FollowCompactStateBadgeText.Text = T("Follow.Badge.Active", "跟随中");
        ApplyFollowStateBadgeColors(
            Color.FromRgb(220, 252, 231),
            Color.FromRgb(34, 197, 94),
            Color.FromRgb(22, 101, 52));
    }

    private void ApplyFollowStateBadgeColors(
        Color background,
        Color border,
        Color foreground)
    {
        FollowStateBadge.Background = new SolidColorBrush(background);
        FollowStateBadge.BorderBrush = new SolidColorBrush(border);
        FollowStateBadgeText.Foreground = new SolidColorBrush(foreground);
        FollowCompactStateBadge.Background = new SolidColorBrush(background);
        FollowCompactStateBadge.BorderBrush = new SolidColorBrush(border);
        FollowCompactStateBadgeText.Foreground = new SolidColorBrush(foreground);
    }

    private sealed class FollowRenderFreezeScope : IDisposable
    {
        private readonly Action _onDispose;
        private bool _isDisposed;

        public FollowRenderFreezeScope(Action onDispose)
        {
            _onDispose = onDispose;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _onDispose();
        }
    }

    private void ShowBlockingError(string title, string message) =>
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    private string T(string key, string chineseFallback) =>
        LocalizationRuntime.GetStringOrFallback(
            key,
            chineseFallback,
            _localization);

    private string F(string key, string chineseFallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(
            key,
            chineseFallback,
            arguments,
            _localization);

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB"];
        var value = (double)bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:F1} {units[unitIndex]}";
    }
}
