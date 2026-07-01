using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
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

    public MainWindow()
    {
        InitializeComponent();
        StartFollowButton.Content = "实时跟随";
        _importCoordinator = new WorkspaceImportCoordinator(
            _controller,
            _dbcParser,
            this,
            this);
        _csvTemplateMatchService = new CsvTemplateMatchService(_controller);
        _csvTemplateMatchService.MatchChanged += (_, result) =>
            Dispatcher.Invoke(() => RefreshCsvMatchStatus(result));

        SignalTree.ItemsSource = _controller.VisibleMessages;
        ChartWorkspace.ExportAvailabilityChanged +=
            (_, _) => RefreshExportAvailability();
        ChartWorkspace.UserViewportChanged += ChartWorkspace_UserViewportChanged;
        Closing += (_, _) =>
        {
            _generationCancellation?.Cancel();
            _followTimer?.Stop();
            _followController?.Stop();
            _csvTemplateMatchService.Dispose();
        };
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        RefreshExportAvailability();
        RefreshFollowAvailability();
    }

    private async void OpenDbc_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 DBC 文件",
            Filter = "DBC 文件 (*.dbc)|*.dbc",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ImportFilesAsync(new[] { dialog.FileName });
        }
    }

    private async void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 CAN 日志",
            Filter = "CAN 日志 (*.asc;*.csv)|*.asc;*.csv|ASC 日志 (*.asc)|*.asc|CSV 日志 (*.csv)|*.csv",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ImportFilesAsync(new[] { dialog.FileName });
        }
    }

    private void CsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        var editor = new CsvTemplateEditorWindow(_templateLibrary)
        {
            Owner = this
        };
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
                _controller.SetLog(
                    _controller.LogPath,
                    template,
                    editor.LastSavedTemplatePath);
                ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
                StartCsvTemplateValidation();
            }

            DiagnosticSummaryText.Text =
                $"当前 CSV 模板：{Path.GetFileName(editor.LastSavedTemplatePath)}";
            RefreshFileStatus();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowBlockingError("CSV 模板加载失败", exception.Message);
        }
    }

    private async void GenerateChart_Click(object sender, RoutedEventArgs e)
    {
        if (_isFollowing)
        {
            ShowBlockingError("无法生成曲线", "请先停止实时跟随。");
            return;
        }

        if (_generationCancellation is not null)
        {
            return;
        }

        _generationCancellation = new CancellationTokenSource();
        SetGeneratingState(true);
        GenerationProgressBar.Value = 0;
        DiagnosticSummaryText.Text = "正在解析日志并解码信号...";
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
                ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
                DiagnosticSummaryText.Text = "已取消。";
                GenerationProgressBar.Value = 0;
                return;
            }

            ProgressDetailText.Text = "生成曲线";
            ChartWorkspace.SetSources(result.Sources);
            GenerationProgressBar.Value = 100;
            ProgressDetailText.Text =
                $"100%    {result.ParseSummary.TotalLines:N0} 行";
            ShowGenerationSummary(result);
        }
        catch (InvalidOperationException exception)
        {
            ShowBlockingError("无法生成曲线", exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidDataException or DecoderFallbackException or
            NotSupportedException)
        {
            _controller.ClearGeneratedResult();
            ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
            GenerationProgressBar.Value = 0;
            DiagnosticSummaryText.Text = "曲线生成失败。";
            ShowBlockingError("曲线生成失败", exception.Message);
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
        DiagnosticSummaryText.Text = "正在取消...";
        _generationCancellation?.Cancel();
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (!ChartWorkspace.HasVisibleSeries)
        {
            ShowBlockingError("无法导出 PNG", "当前没有可导出的可见曲线。");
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
            Title = "导出曲线 PNG",
            Filter = "PNG 图片 (*.png)|*.png",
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
                $"PNG 已导出：{dialog.FileName}";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or
            NotSupportedException)
        {
            ShowBlockingError("PNG 导出失败", exception.Message);
        }
    }

    private void ExportExcel_Click(object sender, RoutedEventArgs e)
    {
        if (_isFollowing)
        {
            ShowBlockingError("无法导出 Excel", "请先停止实时跟随后再导出 Excel。");
            RefreshExportAvailability();
            return;
        }

        if (!_controller.HasGeneratedResult ||
            _controller.GeneratedSources.Count == 0)
        {
            ShowBlockingError("无法导出 Excel", "当前没有可导出的解析数据。");
            RefreshExportAvailability();
            return;
        }

        var defaults = ExcelExportFileDefaults.Create(
            _controller.LogPath,
            DateTimeOffset.Now);
        var dialog = new SaveFileDialog
        {
            Title = "导出解析数据 Excel",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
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
                _controller.GeneratedSources);
            DiagnosticSummaryText.Text = $"Excel 已导出：{dialog.FileName}";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or
            NotSupportedException)
        {
            ShowBlockingError("Excel 导出失败", exception.Message);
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
                ("10 秒", "10"),
                ("30 秒", "30"),
                ("60 秒", "60"),
                ("5 分钟", "300"),
                ("全量", "0")
            });

        var startButton = new Button
        {
            Content = "开始跟随",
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
                            Text = "实时跟随",
                            FontWeight = FontWeights.SemiBold,
                            Margin = new Thickness(0, 0, 0, 8)
                        },
                        CreateLabeledFollowCombo("刷新", _followPopupPollIntervalBox),
                        CreateLabeledFollowCombo("窗口", _followPopupWindowBox),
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
            FollowStatusText.Text = "实时跟随：正在加载现有日志";
            RefreshFollowAvailability();

            var selectedSignals = _controller.SelectedSignals.ToArray();
            var liveSession = new LiveChartLogSeriesSession(
                _controller.Database,
                new LogParseRequest(_controller.LogPath, _controller.CsvTemplate),
                selectedSignals);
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
                : CsvTemplateEncoding.Resolve(_controller.CsvTemplate.Encoding);
            var tailReader = new LogTailReader(
                _controller.LogPath,
                encoding,
                initialResult.TailPosition,
                initialResult.PendingTailBytes);
            _followController = new LogFollowController(_ =>
                tailReader.ReadNewLinesAsync());
            ConfigureFollowTimer();
            FollowStatusText.Text = "实时跟随：等待新数据";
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
            ShowBlockingError("无法开始实时跟随", exception.Message);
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
        FollowStatusText.Text = "实时跟随：等待新数据";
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
        FollowStatusText.Text = "实时跟随：等待新数据";
        RefreshFollowAvailability();
    }

    private void ChartWorkspace_UserViewportChanged(object? sender, EventArgs e)
    {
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
                    "日志文件可能已被替换或覆盖，需要重新开始跟随。");
                return;
            }

            if (poll.ReadResult.Lines.Count == 0)
            {
                FollowStatusText.Text = "实时跟随：等待新数据";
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

            FollowStatusText.Text =
                _isFollowLatestActive
                    ? $"实时跟随：新增 {poll.ReadResult.Lines.Count:N0} 行，累计 {result.ParseSummary.TotalLines:N0} 行"
                    : $"实时跟随：新增 {poll.ReadResult.Lines.Count:N0} 行，自动跟随最新已暂停";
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
            FollowStatusText.Text = "实时跟随：已停止";
        }
    }

    private void HandleTruncatedFollowRead(string message)
    {
        StopFollowSession(updateStatus: false);
        FollowStatusText.Text = $"实时跟随：{message}";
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
        FollowStatusText.Text = "实时跟随：已暂停";
        RefreshFollowAvailability();
    }

    private void PauseFollowLatestForUserView()
    {
        _isFollowLatestActive = false;
        DeferPendingFollowRender();
        RenderCurrentFollowFullRange();
        FollowStatusText.Text = "实时跟随：自动跟随最新已暂停";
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

    private void OnlySelectedSignals_Changed(object sender, RoutedEventArgs e)
    {
        _controller.SetShowOnlySelectedSignals(OnlySelectedSignalsCheckBox.IsChecked == true);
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
        StartCsvTemplateValidation();

    private void CancelCsvTemplateValidation_Click(object sender, RoutedEventArgs e) =>
        _csvTemplateMatchService.Cancel();

    private void ChangeCsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.LogPath is null ||
            !_controller.RequiresCsvTemplateMatch)
        {
            return;
        }

        if (!TrySelectTemplate(out var template, out var templatePath))
        {
            return;
        }

        _controller.SetLog(_controller.LogPath, template, templatePath);
        ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
        RefreshFileStatus();
        StartCsvTemplateValidation();
    }

    private async Task ImportFilesAsync(IEnumerable<string> filePaths)
    {
        if (_isGenerating || _isFollowing)
        {
            DiagnosticSummaryText.Text = _isFollowing
                ? "正在实时跟随，请先停止跟随后再导入文件。"
                : "正在生成曲线，暂不能导入文件。";
            return;
        }

        var result = await _importCoordinator.ImportAsync(filePaths);
        if (result.IsCanceled)
        {
            DiagnosticSummaryText.Text = result.ErrorMessage ?? "已取消。";
            return;
        }

        if (!result.IsSuccess)
        {
            ShowBlockingError("导入失败", result.ErrorMessage ?? "文件导入失败。");
            return;
        }

        RefreshSignalTree();
        DatabaseSummaryText.Text = _controller.Database is null
            ? "DBC 尚未加载"
            : $"{_controller.Messages.Count} 个报文 · " +
                $"{_controller.Messages.Sum(message => message.Signals.Count)} 个信号";
        ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
        GenerationProgressBar.Value = 0;
        ProgressDetailText.Text = "0%    0 行    0 B / 0 B";
        DiagnosticSummaryText.Text = result.WarningCount == 0
            ? "文件导入完成，等待生成曲线。"
            : $"文件导入完成，DBC 包含 {result.WarningCount} 个警告。";
        RefreshFileStatus();
        StartCsvTemplateValidation();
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

        await ImportFilesAsync(files);
    }

    private void UpdateDragOverlay(DragEventArgs e)
    {
        if (_isGenerating || _isFollowing)
        {
            e.Effects = DragDropEffects.None;
            DragImportStatusText.Text = _isFollowing
                ? "正在实时跟随，请先停止跟随后再导入文件"
                : "正在生成曲线，暂不能导入文件";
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
            ? "释放以导入文件"
            : "无法导入这些文件";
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
        var message = "将替换当前已加载的文件：" +
            Environment.NewLine +
            string.Join(Environment.NewLine, replacementItems) +
            Environment.NewLine +
            "是否继续？";
        return MessageBox.Show(
            this,
            message,
            "确认替换",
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

    private void RefreshCsvMatchStatus(CsvTemplateMatchResult result)
    {
        CsvMatchStatusText.Foreground = result.Status == CsvTemplateMatchStatus.Failed
            ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
            : new SolidColorBrush(Color.FromRgb(100, 116, 139));
        CsvMatchStatusText.Text = result.Status switch
        {
            CsvTemplateMatchStatus.NotValidated => _controller.RequiresCsvTemplateMatch
                ? "CSV 模板匹配：未验证"
                : "CSV 模板匹配：不适用",
            CsvTemplateMatchStatus.Validating => "CSV 模板匹配：验证中...",
            CsvTemplateMatchStatus.Passed =>
                $"CSV 模板匹配：通过（{result.SuccessRate:P1}，{result.CandidateRows:N0} 行）",
            CsvTemplateMatchStatus.Failed =>
                $"CSV 模板匹配：失败（{result.SuccessRate:P1}，{FirstIssue(result)}）",
            CsvTemplateMatchStatus.Canceled => "CSV 模板匹配：已取消",
            _ => "CSV 模板匹配：未知"
        };

        if (result.Status == CsvTemplateMatchStatus.Validating)
        {
            CsvMatchStatusText.Text = "CSV 模板匹配：验证中... 0 / 1,000 行";
        }

        var requiresCsv = _controller.RequiresCsvTemplateMatch;
        ValidateCsvTemplateButton.IsEnabled = !_isGenerating && !_isFollowing && requiresCsv;
        CancelCsvTemplateValidationButton.IsEnabled =
            !_isGenerating && !_isFollowing && result.Status == CsvTemplateMatchStatus.Validating;
        ChangeCsvTemplateButton.IsEnabled = !_isGenerating && !_isFollowing && requiresCsv;
        EditCsvTemplateButton.IsEnabled = !_isGenerating && !_isFollowing && requiresCsv;
        CsvTemplateButton.IsEnabled = !_isGenerating && !_isFollowing;
        RefreshGenerateAvailability();
        RefreshFollowAvailability();
    }

    private static string FirstIssue(CsvTemplateMatchResult result) =>
        result.Issues.Count == 0
            ? "没有错误摘要"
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
            WorkspaceImportFileType.Log => "日志",
            _ => "不支持"
        };

    private void RefreshSignalTree()
    {
        SignalTree.ItemsSource = null;
        SignalTree.ItemsSource = _controller.VisibleMessages;
        RefreshSelectionCount();
    }

    private void RefreshSelectionCount() =>
        SelectedSignalCountText.Text = $"已选 {_controller.SelectedSignals.Count}";

    private void RefreshFileStatus()
    {
        var database = _controller.DatabasePath is null
            ? "尚未选择"
            : Path.GetFileName(_controller.DatabasePath);
        var log = _controller.LogPath is null
            ? "尚未选择"
            : Path.GetFileName(_controller.LogPath);
        var template = _controller.CsvTemplatePath is null
            ? "不适用"
            : Path.GetFileName(_controller.CsvTemplatePath);
        FileStatusText.Text =
            $"DBC: {database}    日志: {log}    模板: {template}";
    }

    private void UpdateProgress(LogParseProgress progress)
    {
        GenerationProgressBar.Value = progress.Percent;
        DiagnosticSummaryText.Text = progress.Stage;
        ProgressDetailText.Text =
            $"{progress.Percent:F1}%    {progress.ProcessedLines:N0} 行    " +
            $"{FormatBytes(progress.ProcessedBytes)} / {FormatBytes(progress.TotalBytes)}";
    }

    private void ShowGenerationSummary(WorkspaceGenerationResult result)
    {
        var parse = result.ParseSummary;
        var decoding = result.DecodingSummary;
        DiagnosticSummaryText.Text =
            $"数据帧 {parse.DataFrames:N0}    错误行 {parse.ErrorLines:N0}    " +
            $"跳过 {parse.IgnoredLines + parse.RemoteFrames:N0}    " +
            $"远程帧 {parse.RemoteFrames:N0}    错误帧 {parse.ErrorFrames:N0}    " +
            $"时间警告 {parse.TimestampRegressions:N0}    " +
            $"未知 ID {decoding.UnknownFrameCount:N0}    " +
            $"解码失败 {decoding.DecodeFailureCount:N0}    " +
            $"未出现信号 {decoding.MissingSignals.Count:N0}";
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
            FollowStateBadgeText.Text = "未跟随";
            FollowCompactStateBadgeText.Text = "未跟随";
            ApplyFollowStateBadgeColors(
                Color.FromRgb(226, 232, 240),
                Color.FromRgb(203, 213, 225),
                Color.FromRgb(51, 65, 85));
            return;
        }

        if (isPaused || !_isFollowLatestActive)
        {
            FollowStateBadgeText.Text = "已暂停";
            FollowCompactStateBadgeText.Text = "已暂停";
            ApplyFollowStateBadgeColors(
                Color.FromRgb(254, 243, 199),
                Color.FromRgb(245, 158, 11),
                Color.FromRgb(146, 64, 14));
            return;
        }

        FollowStateBadgeText.Text = "跟随中";
        FollowCompactStateBadgeText.Text = "跟随中";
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
