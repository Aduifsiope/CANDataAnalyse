using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using ScottPlot;

namespace CanDataAnalyse.App.Charting;

public partial class ChartWorkspaceControl : UserControl
{
    private readonly ChartWorkspaceController _controller = new();
    private readonly ObservableCollection<ChartSignalValueItem> _signalItems = new();
    private readonly Dictionary<ChartSeriesKey, ChartSignalValueItem> _signalItemsByKey = new();
    private readonly DispatcherTimer _refreshTimer;
    private ScottPlotChartAdapter? _adapter;
    private Point? _selectionStart;
    private Pixel? _selectionStartPixel;
    private Plot? _selectionPlot;
    private double? _cursorASeconds;
    private double? _cursorBSeconds;
    private bool _measurementCursorEnabled;
    private bool _isLoaded;
    private Point? _plotMouseDownPoint;
    private bool _hasReportedViewportChangeForCurrentDrag;
    private bool _isDraggingMeasurementCursor;
    private bool _isRefreshingSignalItems;
    private ChartWorkspaceViewport? _lastRenderedViewport;
    private Popup? _lineWidthPopup;
    private readonly ILocalizationService? _localization;
    private bool _onlineActive;
    private bool _relativeTimeDisplay;
    private bool _onlineCalendarTime;
    private OnlineChartTimeAnchor? _onlineTimeAnchor;
    private bool _onlineViewportChangePending;
    private IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? _lastOnlineYRanges;
    private Func<(IReadOnlyList<ChartSeriesSource> Sources,
        IReadOnlyList<OnlineSignalSample> Samples)>? _onlineSnapshotProvider;

    public ChartWorkspaceControl()
    {
        InitializeComponent();
        _localization = LocalizationRuntime.IsInitialized
            ? LocalizationRuntime.Current
            : null;
        SignalItemsControl.ItemsSource = _signalItems;
        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _refreshTimer.Tick += RefreshTimer_Tick;
        Loaded += ChartWorkspaceControl_Loaded;
        PlotControl.AddHandler(
            MouseLeftButtonUpEvent,
            new MouseButtonEventHandler(PlotControl_MouseLeftButtonUp),
            handledEventsToo: true);
        PlotControl.AddHandler(
            PreviewMouseDownEvent,
            new MouseButtonEventHandler(PlotControl_PreviewMouseDown),
            handledEventsToo: true);
        PlotControl.AddHandler(
            PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(PlotControl_PreviewMouseLeftButtonDown),
            handledEventsToo: true);
        PlotControl.AddHandler(
            PreviewMouseMoveEvent,
            new MouseEventHandler(PlotControl_PreviewMouseMove),
            handledEventsToo: true);
        PlotControl.AddHandler(
            MouseWheelEvent,
            new MouseWheelEventHandler(PlotControl_MouseWheel),
            handledEventsToo: true);
    }

    public void RefreshLocalizedText()
    {
        MeasurementCursorHelpText.Text =
            T("Chart.Measurement.Help", "拖动图表上的 A/B 手柄调整测量区间");
        DiagnosticText.Text = Diagnostics.Count == 0
            ? string.Empty
            : F(
                "Chart.DiagnosticsFormat",
                "未显示 {0} 个异常信号",
                Diagnostics.Count);
        _adapter?.RefreshLocalizedText();
        RefreshSignalItems(resetValues: false);
    }

    public bool HasInconsistentUnits { get; private set; }

    public IReadOnlyList<ChartSeriesDiagnostic> Diagnostics { get; private set; } =
        Array.Empty<ChartSeriesDiagnostic>();

    public event EventHandler? ExportAvailabilityChanged;

    public event EventHandler? UserViewportChanged;

    public bool HasVisibleSeries => _controller.HasVisibleSeries;

    public Size PlotPixelSize => PngExportPixelSize.Calculate(
        new Size(PlotControl.ActualWidth, PlotControl.ActualHeight),
        VisualTreeHelper.GetDpi(PlotControl));

    public void SetSources(IEnumerable<ChartSeriesSource> sources, bool relativeTime = false)
    {
        _onlineActive = false;
        _controller.ReadSourceProvider = null;
        _relativeTimeDisplay = relativeTime;
        _onlineCalendarTime = false;
        _onlineTimeAnchor = null;
        _onlineSnapshotProvider = null;
        _adapter?.SetOnlineRelativeTime(relativeTime);
        _controller.SetSources(sources);
        RefreshSignalItems(resetValues: true);
        if (_isLoaded)
        {
            ResetAndRender(preserveYRanges: false);
        }

        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateSourcesPreservingViewport(
        IEnumerable<ChartSeriesSource> sources,
        bool render = true)
    {
        _controller.SetSources(sources);
        RefreshSignalItems(resetValues: true);
        if (_isLoaded && render)
        {
            RenderCurrentViewport(preserveYRanges: true);
        }

        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetMode(ChartDisplayMode mode)
    {
        _controller.SetMode(mode);
        OverlayModeButton.IsChecked = mode == ChartDisplayMode.Overlay;
        StackedModeButton.IsChecked = mode == ChartDisplayMode.StackedSignals;
        RefreshSignalItems(resetValues: false);
        if (_isLoaded)
        {
            RenderCurrentViewport(preserveYRanges: false);
        }
    }

    public void ApplyFollowLatestWindow(TimeSpan? window)
    {
        if (_adapter is null)
        {
            return;
        }

        var viewport = _controller.GetFollowLatestViewport(window, GetPixelWidth());
        Render(
            viewport,
            preservedYRanges: null,
            applyPreservedYAxisRanges: false,
            fitAutoYAxisToViewport: true,
            overrideManualYAxisRanges: true);
    }

    public void StartLiveSources(
        IEnumerable<ChartSeriesSource> sources,
        TimeSpan? window)
    {
        _controller.SetSources(sources);
        RefreshSignalItems(resetValues: true);
        UpdateLatestValues();
        if (_adapter is null)
        {
            return;
        }

        var viewport = _controller.GetFollowLatestViewport(window, GetPixelWidth());
        RenderLive(
            viewport,
            preservedYRanges: null,
            fitAutoYAxisToViewport: true,
            overrideManualYAxisRanges: true);
        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateLiveSources(
        IEnumerable<ChartSeriesSource> sources,
        TimeSpan? window,
        bool followLatestActive)
    {
        _controller.SetSources(sources, resetLineWidths: false);
        RefreshSignalItems(resetValues: false);
        UpdateLatestValues();
        if (_adapter is null)
        {
            return;
        }

        if (followLatestActive)
        {
            var viewport = _controller.GetFollowLatestViewport(window, GetPixelWidth());
            RenderLive(
                viewport,
                preservedYRanges: null,
                fitAutoYAxisToViewport: true,
                overrideManualYAxisRanges: true);
        }
        else
        {
            RenderLive(
                _adapter.GetCurrentViewport(GetPixelWidth()),
                _adapter.CaptureYRanges(),
                fitAutoYAxisToViewport: false,
                overrideManualYAxisRanges: false);
        }

        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StartOnlineSources(
        IReadOnlyList<ChartSeriesSource> sources,
        IReadOnlyList<OnlineSignalSample> samples,
        Func<(IReadOnlyList<ChartSeriesSource> Sources,
            IReadOnlyList<OnlineSignalSample> Samples)> snapshotProvider,
        bool followLatest = true)
    {
        ArgumentNullException.ThrowIfNull(snapshotProvider);
        var wasOnline = _onlineActive;
        if (CommitPendingOnlineInteraction()) followLatest = false;
        var preservedViewport = wasOnline && !followLatest
            ? _adapter?.GetCurrentViewport(GetPixelWidth())
            : null;
        var preservedYRanges = wasOnline ? _adapter?.CaptureYRanges() : null;
        _onlineSnapshotProvider = snapshotProvider;
        _onlineActive = true;
        _controller.ReadSourceProvider = source => _adapter?.ResolveReadSource(source) ?? source;
        _relativeTimeDisplay = false;
        _adapter?.SetOnlineRelativeTime(true);
        if (_onlineCalendarTime) _adapter?.SetOnlineTimeAnchor(_onlineTimeAnchor);
        _controller.SetSources(sources, resetLineWidths: !wasOnline);
        RefreshSignalItems(resetValues: !wasOnline);
        if (_adapter is not null)
        {
            var viewport = preservedViewport ??
                (sources.Count == 0 && _onlineTimeAnchor is { } anchor
                    ? new ChartWorkspaceViewport(anchor.DeviceStartSeconds - 60,
                        anchor.DeviceStartSeconds, GetPixelWidth())
                    : _controller.GetFollowLatestViewport(TimeSpan.FromSeconds(60), GetPixelWidth()));
            RenderLive(viewport, preservedYRanges,
                fitAutoYAxisToViewport: false,
                overrideManualYAxisRanges: false);
            _adapter.ResetOnlineSamples(samples,
                key => !_controller.HasManualYAxisRange(key));
            if (followLatest) _adapter.FollowOnlineLatest();
            RememberOnlineViewport();
        }
        UpdateOnlineValueItems(samples);
        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResumeOnlineFollowLatest()
    {
        if (!_onlineActive || _adapter is null) return;
        if (_onlineViewportChangePending) ProcessOnlineViewportInteraction();
        _adapter.FollowOnlineLatest();
        RememberOnlineViewport();
    }

    public void SetOnlineTimeAnchor(OnlineChartTimeAnchor? anchor)
    {
        _onlineCalendarTime = true;
        _onlineTimeAnchor = anchor;
        if (_onlineActive) _adapter?.SetOnlineTimeAnchor(anchor);
    }

    public void AppendOnlineSamples(
        IReadOnlyList<OnlineSignalSample> samples,
        long? firstRetainedSequence,
        bool followLatest)
    {
        if (!_onlineActive || _adapter is null) return;
        if (CommitPendingOnlineInteraction()) followLatest = false;
        if (firstRetainedSequence.HasValue)
            _adapter.TrimOnlineBefore(firstRetainedSequence.Value);
        _adapter.AppendOnlineSamples(
            samples, followLatest, key => !_controller.HasManualYAxisRange(key));
        if (samples.Count == 0) _adapter.RefreshOnlineViewport();
        UpdateOnlineValueItems(samples);
        if (_measurementCursorEnabled)
            RefreshMeasurementCursorValues(updatePlot: false);
        RememberOnlineViewport();
    }

    private void UpdateOnlineValueItems(IReadOnlyList<OnlineSignalSample> samples)
    {
        var latestBySignal = new Dictionary<ChartSeriesKey, OnlineSignalSample>();
        foreach (var sample in samples)
            latestBySignal[ChartSeriesKey.From(sample.Signal)] = sample;
        foreach (var (key, sample) in latestBySignal)
        {
            if (_signalItemsByKey.TryGetValue(key, out var item) && item.IsVisible)
                item.UpdateOnlineValue(sample.TimeSeconds, sample.Value,
                    FormatCursorTime(sample.TimeSeconds));
        }
    }

    private void RefreshOnlineStructure(
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges,
        bool fitAutoYAxisToViewport,
        bool overrideManualYAxisRanges)
    {
        if (!_onlineActive || _onlineSnapshotProvider is null || _adapter is null) return;
        var snapshot = _onlineSnapshotProvider();
        _controller.SetSources(snapshot.Sources, resetLineWidths: false);
        RefreshSignalItems(resetValues: false);
        RenderLive(
            viewport, preservedYRanges,
            fitAutoYAxisToViewport, overrideManualYAxisRanges);
        _adapter.ResetOnlineSamples(snapshot.Samples,
            key => !_controller.HasManualYAxisRange(key));
        UpdateOnlineValueItems(snapshot.Samples);
        RememberOnlineViewport();
    }

    public void ExportPng(string path, PngExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!HasVisibleSeries)
        {
            throw new InvalidOperationException(T(
                "Error.NoVisibleCurves",
                "当前没有可导出的可见曲线。"));
        }

        if (_adapter is null)
        {
            throw new InvalidOperationException(T(
                "Chart.NotInitialized",
                "曲线控件尚未完成初始化。"));
        }

        var legendLayout = PngExportLegendLayout.Create(
            options.Width,
            _controller.LegendItems
                .Where(item => item.IsVisible)
                .Select(item => new PngExportLegendItem(
                    FormatExportLegendLabel(item),
                    item.Color,
                    _controller.GetLineWidth(item.Key))));
        var chartHeight = options.Height - legendLayout.Height;
        if (chartHeight <= 0)
        {
            throw new InvalidOperationException(
                T(
                    "Export.LegendTooWide",
                    "导出图例无法完整放下，请隐藏部分曲线后重试。"));
        }

        var temporaryChartPath = Path.Combine(
            Path.GetTempPath(),
            $"CanDataAnalyse-Chart-{Guid.NewGuid():N}.png");
        try
        {
            _adapter.SavePng(temporaryChartPath, options.Width, chartHeight);
            PngExportLegendComposer.Compose(
                temporaryChartPath,
                path,
                options.Width,
                options.Height,
                legendLayout);
        }
        finally
        {
            File.Delete(temporaryChartPath);
        }
    }

    private void ChartWorkspaceControl_Loaded(object sender, RoutedEventArgs e)
    {
        var hadAdapter = _adapter is not null;
        _adapter ??= new ScottPlotChartAdapter(PlotControl);
        _adapter.SetOnlineRelativeTime(_onlineActive || _relativeTimeDisplay);
        if (_onlineActive && _onlineCalendarTime) _adapter.SetOnlineTimeAnchor(_onlineTimeAnchor);
        _isLoaded = true;
        if (hadAdapter && _onlineActive)
            _adapter.RefreshOnlineViewport();
        else
            ResetAndRender(preserveYRanges: false);
        RememberOnlineViewport();
    }

    private void OverlayMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        SetMode(ChartDisplayMode.Overlay);
    }

    private void StackedMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        SetMode(ChartDisplayMode.StackedSignals);
    }

    private void MeasurementCursorToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        _measurementCursorEnabled = MeasurementCursorToggleButton.IsChecked == true;
        MeasurementCursorStatusText.Visibility = _measurementCursorEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        MeasurementCursorHelpText.Visibility = _measurementCursorEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        foreach (var item in _signalItems)
        {
            item.SetMeasurementVisibility(_measurementCursorEnabled);
        }

        if (_measurementCursorEnabled)
        {
            InitializeMeasurementCursors();
            RefreshMeasurementCursorValues();
            return;
        }

        ClearMeasurementCursorValues(clearLatestHoverValue: false);
    }

    private void SignalButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChartSignalValueItem item })
        {
            return;
        }

        SignalItemsControl.SelectedItem = item;
        ToggleSignalVisibility(item);
    }

    private void SignalVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChartSignalValueItem item })
        {
            return;
        }

        e.Handled = true;
        ToggleSignalVisibility(item);
    }

    private void ToggleSignalVisibility(ChartSignalValueItem item)
    {
        _controller.ToggleVisibility(item.Key);
        RefreshSignalItems(resetValues: false);
        if (_signalItemsByKey.TryGetValue(item.Key, out var updatedItem))
        {
            if (updatedItem.IsVisible)
            {
                if (_controller.Mode != ChartDisplayMode.StackedSignals ||
                    _adapter?.SetSeriesVisibility(item.Key, true) != true)
                {
                    RenderCurrentViewport(
                        preserveYRanges: true,
                        commitPreservedYAxisRangesWhenXUnchanged: false);
                }
            }
            else
            {
                _adapter?.SetSeriesVisibility(item.Key, false);
            }
        }

        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FitXAxis_Click(object sender, RoutedEventArgs e)
    {
        ResetAndRender(preserveYRanges: true);
        if (_onlineActive)
        {
            RememberOnlineViewport();
            UserViewportChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void FitYAxis_Click(object sender, RoutedEventArgs e)
    {
        if (_adapter is null)
        {
            return;
        }

        _controller.FitYAxisToViewport(_adapter.GetCurrentViewport(GetPixelWidth()));
        RefreshSignalItems(resetValues: false);
        RenderCurrentViewport(preserveYRanges: false);
    }

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        _controller.ResetAllYAxisRanges();
        ResetAndRender(preserveYRanges: false);
    }

    private void DedicatedYAxis_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChartSignalValueItem item })
        {
            return;
        }

        e.Handled = true;
        if (!_controller.ToggleDedicatedYAxis(item.Key))
        {
            DiagnosticText.Text = _controller.LastYAxisToggleError ??
                T("Chart.YAxis.MoreUnavailable", "无法显示更多 Y 轴。");
            return;
        }

        DiagnosticText.Text = string.Empty;
        RefreshSignalItems(resetValues: false);
        RenderCurrentViewport(
            preserveYRanges: true,
            commitPreservedYAxisRangesWhenXUnchanged: false);
    }

    private void YAxisTickAlignmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.Mode != ChartDisplayMode.Overlay)
        {
            DiagnosticText.Text = T(
                "Chart.YAxisAlignment.OverlayOnly",
                "仅单图叠加可用。");
            return;
        }

        var availableWidth = Math.Max(280d, ActualWidth - 32d);
        YAxisTickAlignmentPopupBorder.Width = Math.Min(330d, availableWidth);
        YAxisTickAlignmentPopup.HorizontalOffset =
            Math.Min(0d, YAxisTickAlignmentButton.ActualWidth - YAxisTickAlignmentPopupBorder.Width);
        YAxisTickAlignmentPopup.IsOpen = true;
    }

    private void YAxisTickReferenceComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_isRefreshingSignalItems ||
            YAxisTickReferenceComboBox.SelectedItem is not ChartSignalValueItem item)
        {
            return;
        }

        _controller.SetYAxisTickReference(item.Key);
        RefreshSignalItems(resetValues: false);
    }

    private void ApplyYAxisTickAlignment_Click(object sender, RoutedEventArgs e) =>
        ApplyYAxisTickAlignmentFromSignalItems();

    private void ClearYAxisTickAlignment_Click(object sender, RoutedEventArgs e)
    {
        _controller.ClearYAxisTickAlignments();
        DiagnosticText.Text = string.Empty;
        RefreshSignalItems(resetValues: false);
        RenderCurrentViewport(preserveYRanges: false);
    }

    private void ApplyYAxisTickAlignmentFromSignalItems()
    {
        var participants = new List<(ChartSeriesKey Key, double Value, double Step)>();
        var nonParticipants = new List<ChartSeriesKey>();

        foreach (var item in _signalItems.Where(item => item.IsVisible))
        {
            if (!item.IsYAxisAlignmentParticipant)
            {
                nonParticipants.Add(item.Key);
                continue;
            }

            if (!TryParseDouble(item.YAxisAlignmentValueText, out var value))
            {
                DiagnosticText.Text = F(
                    "Chart.YAxisAlignment.InvalidValue",
                    "Y 轴对齐值无效：{0}",
                    item.DisplayName);
                return;
            }

            if (!TryParseDouble(item.YAxisAlignmentStepText, out var step) ||
                step <= 0)
            {
                DiagnosticText.Text = F(
                    "Chart.YAxisAlignment.InvalidStep",
                    "Y 轴步长无效：{0}",
                    item.DisplayName);
                return;
            }

            participants.Add((
                item.Key,
                value,
                step));
        }

        foreach (var key in nonParticipants)
        {
            _controller.RemoveYAxisTickAlignment(key);
        }

        foreach (var (key, value, step) in participants)
        {
            _controller.SetYAxisTickAlignment(
                key,
                value,
                step,
                true);
        }

        DiagnosticText.Text = string.Empty;
        RefreshSignalItems(resetValues: false);
        RenderCurrentViewport(preserveYRanges: false);
    }

    private void ApplyLineWidth(ChartSignalValueItem item, double lineWidth)
    {
        try
        {
            _controller.SetLineWidth(item.Key, lineWidth);
        }
        catch (ArgumentException exception)
        {
            DiagnosticText.Text = exception.Message;
            return;
        }

        DiagnosticText.Text = string.Empty;
        item.ApplyLineWidth(_controller.GetLineWidth(item.Key));
        if (_lineWidthPopup is not null)
        {
            _lineWidthPopup.IsOpen = false;
        }

        RenderCurrentViewport(preserveYRanges: true);
    }

    private void LineWidth_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChartSignalValueItem item } button)
        {
            return;
        }

        e.Handled = true;
        if (_lineWidthPopup is not null)
        {
            _lineWidthPopup.IsOpen = false;
        }

        var input = new TextBox
        {
            Text = item.LineWidthText,
            Width = 58,
            Margin = new Thickness(0, 5, 6, 0)
        };
        var manualApply = new Button
        {
            Content = T("Chart.Apply", "应用"),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 5, 0, 0)
        };
        Controls.ButtonIcon.SetGlyph(manualApply, Controls.ButtonIcon.Apply);
        manualApply.SetResourceReference(ContentControl.ContentTemplateProperty, "IconButtonContent");
        manualApply.Click += (_, _) =>
        {
            if (TryParseLineWidth(input.Text, out var lineWidth))
            {
                ApplyLineWidth(item, lineWidth);
            }
            else
            {
                DiagnosticText.Text = T(
                    "Chart.LineWidthInvalid",
                    "线宽必须是 0.5 到 6 之间的数字。");
            }
        };

        var presetPanel = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal
        };
        foreach (var preset in new[] { 1d, 1.5d, 2d, 3d, 4d })
        {
            var presetButton = new Button
            {
                Content = preset.ToString("0.###", CultureInfo.InvariantCulture),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 5, 0)
            };
            presetButton.Click += (_, _) => ApplyLineWidth(item, preset);
            presetPanel.Children.Add(presetButton);
        }

        var manualPanel = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal
        };
        manualPanel.Children.Add(input);
        manualPanel.Children.Add(manualApply);

        var content = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = T("Chart.LineWidth", "线宽").Trim(),
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 0, 0, 6)
                    },
                    presetPanel,
                    manualPanel
                }
            }
        };

        _lineWidthPopup = new Popup
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = content
        };
        _lineWidthPopup.IsOpen = true;
        input.Focus();
        input.SelectAll();
    }

    private static bool TryParseLineWidth(string text, out double lineWidth)
    {
        if (double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out lineWidth))
        {
            return true;
        }

        return double.TryParse(
            text,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out lineWidth);
    }

    private static bool TryParseDouble(string text, out double value)
    {
        if (double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out value))
        {
            return double.IsFinite(value);
        }

        return double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value) &&
            double.IsFinite(value);
    }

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

    private void PlotControl_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ResetView_Click(sender, e);
    }

    private void PlotControl_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_onlineActive)
        {
            ScheduleOnlineViewportInteraction();
            return;
        }
        UserViewportChanged?.Invoke(this, EventArgs.Empty);
        Dispatcher.BeginInvoke(
            UpdateMarkerVisibilityForCurrentViewport,
            DispatcherPriority.Background);
    }

    private void PlotControl_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ScheduleViewportRefresh(userInitiated: false);

    private void PlotControl_PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_measurementCursorEnabled &&
            (Keyboard.Modifiers & ModifierKeys.Shift) == 0 &&
            _adapter is not null &&
            _adapter.TryBeginMeasurementCursorDrag(
                PlotControl.GetPlotPixelPosition(e)))
        {
            _isDraggingMeasurementCursor = true;
            _plotMouseDownPoint = null;
            PlotControl.Cursor = Cursors.SizeWE;
            PlotControl.CaptureMouse();
            e.Handled = true;
            return;
        }

        TrackUserPointerDown(e.GetPosition(PlotControl));

        if (_selectionStart is not null ||
            (Keyboard.Modifiers & ModifierKeys.Shift) == 0 ||
            _adapter is null)
        {
            return;
        }

        var point = e.GetPosition(PlotControl);
        var pixel = PlotControl.GetPlotPixelPosition(e);
        _selectionPlot = _adapter.GetPlotAtPixel(pixel);
        if (_selectionPlot is null)
        {
            _plotMouseDownPoint = null;
            return;
        }

        _selectionStart = point;
        _selectionStartPixel = pixel;
        PlotControl.CaptureMouse();
        SelectionRectangle.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionRectangle, point.X);
        Canvas.SetTop(SelectionRectangle, point.Y);
        SelectionRectangle.Width = 0;
        SelectionRectangle.Height = 0;
        e.Handled = true;
    }

    private void PlotControl_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingMeasurementCursor && _adapter is not null)
        {
            if (_adapter.TryDragMeasurementCursor(
                PlotControl.GetPlotPixelPosition(e),
                out var cursorA,
                out var cursorB))
            {
                _cursorASeconds = cursorA;
                _cursorBSeconds = cursorB;
                RefreshMeasurementCursorValues(updatePlot: false);
            }

            e.Handled = true;
            return;
        }

        if (_selectionStart is null)
        {
            if (IsAnyMouseButtonPressed(e))
            {
                TryNotifyUserViewportDrag(e.GetPosition(PlotControl));
            }

            return;
        }

        var current = e.GetPosition(PlotControl);
        var left = Math.Min(_selectionStart.Value.X, current.X);
        var top = Math.Min(_selectionStart.Value.Y, current.Y);
        Canvas.SetLeft(SelectionRectangle, left);
        Canvas.SetTop(SelectionRectangle, top);
        SelectionRectangle.Width = Math.Abs(current.X - _selectionStart.Value.X);
        SelectionRectangle.Height = Math.Abs(current.Y - _selectionStart.Value.Y);
        e.Handled = true;
    }

    private void PlotControl_PreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_isDraggingMeasurementCursor)
        {
            EndMeasurementCursorDrag(releaseMouseCapture: true);
            e.Handled = true;
            return;
        }

        if (_selectionStart is null ||
            _selectionStartPixel is null ||
            _selectionPlot is null ||
            _adapter is null)
        {
            return;
        }

        var endPoint = e.GetPosition(PlotControl);
        var startPoint = _selectionStart.Value;
        var endPixel = PlotControl.GetPlotPixelPosition(e);
        var startPixel = _selectionStartPixel.Value;
        SelectionRectangle.Visibility = Visibility.Collapsed;
        _selectionStart = null;
        _selectionStartPixel = null;
        _plotMouseDownPoint = null;
        PlotControl.ReleaseMouseCapture();

        if (Math.Abs(endPoint.X - startPoint.X) >= 4 &&
            Math.Abs(endPoint.Y - startPoint.Y) >= 4)
        {
            var start = _adapter.GetCoordinates(_selectionPlot, startPixel);
            var end = _adapter.GetCoordinates(_selectionPlot, endPixel);
            var range = new CoordinateRect(
                Math.Min(start.X, end.X),
                Math.Max(start.X, end.X),
                Math.Min(start.Y, end.Y),
                Math.Max(start.Y, end.Y));
            _adapter.SetRange(_selectionPlot, range);
            UpdateMarkerVisibilityForCurrentViewport();
            if (_onlineActive) ProcessOnlineViewportInteraction();
            else UserViewportChanged?.Invoke(this, EventArgs.Empty);
        }

        _selectionPlot = null;
        e.Handled = true;
    }

    private void PlotControl_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDraggingMeasurementCursor)
        {
            EndMeasurementCursorDrag(releaseMouseCapture: false);
        }
    }

    private void ChartWorkspaceControl_Unloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _refreshTimer.Stop();
        EndMeasurementCursorDrag(releaseMouseCapture: false);
    }

    private void EndMeasurementCursorDrag(bool releaseMouseCapture)
    {
        _isDraggingMeasurementCursor = false;
        _adapter?.EndMeasurementCursorDrag();
        PlotControl.Cursor = null;
        if (releaseMouseCapture && PlotControl.IsMouseCaptured)
        {
            PlotControl.ReleaseMouseCapture();
        }
    }

    private void PlotControl_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_onlineActive)
        {
            ScheduleOnlineViewportInteraction();
            _plotMouseDownPoint = null;
            return;
        }
        if (_selectionStart is not null)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                var endPoint = e.GetPosition(PlotControl);
                var startPoint = _plotMouseDownPoint;
                _plotMouseDownPoint = null;
                var moved = startPoint.HasValue &&
                    (Math.Abs(endPoint.X - startPoint.Value.X) >= 4 ||
                     Math.Abs(endPoint.Y - startPoint.Value.Y) >= 4);
                if (moved)
                {
                    UpdateMarkerVisibilityForCurrentViewport();
                    if (!_hasReportedViewportChangeForCurrentDrag)
                    {
                        UserViewportChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            },
            DispatcherPriority.Background);
    }

    private void PlotControl_PreviewMouseDown(object sender, MouseButtonEventArgs e) =>
        TrackUserPointerDown(e.GetPosition(PlotControl));

    private void PlotControl_MouseMove(object sender, MouseEventArgs e)
    {
        if (_selectionStart is not null || _adapter is null)
        {
            return;
        }

        var pixel = PlotControl.GetPlotPixelPosition(e);
        var activePlot = _adapter.GetPlotAtPixel(pixel);
        if (activePlot is null)
        {
            return;
        }

        var coordinates = _adapter.GetCoordinates(activePlot, pixel);
        var samples = _controller.GetCursorSamples(coordinates.X);
        _adapter.ShowCursor(coordinates.X, samples, activePlot, coordinates.Y);
        UpdateCursorValues(samples);
    }

    private void PlotControl_MouseLeave(object sender, MouseEventArgs e)
    {
        _adapter?.HideCursor();
    }

    private void ScheduleViewportRefresh(bool userInitiated)
    {
        if (!_isLoaded)
        {
            return;
        }

        if (userInitiated)
        {
            UserViewportChanged?.Invoke(this, EventArgs.Empty);
        }

        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private bool TryNotifyUserViewportDrag(Point currentPoint)
    {
        if (!_isLoaded ||
            _plotMouseDownPoint is null ||
            (!_onlineActive && _hasReportedViewportChangeForCurrentDrag))
        {
            return false;
        }

        if (Math.Abs(currentPoint.X - _plotMouseDownPoint.Value.X) < 4 &&
            Math.Abs(currentPoint.Y - _plotMouseDownPoint.Value.Y) < 4)
        {
            return false;
        }

        if (_onlineActive)
        {
            ScheduleOnlineViewportInteraction();
            return true;
        }
        _hasReportedViewportChangeForCurrentDrag = true;
        UserViewportChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void UpdateMarkerVisibilityForCurrentViewport()
    {
        if (_adapter is null)
        {
            return;
        }

        _adapter.UpdateMarkerVisibility(
            _adapter.GetCurrentViewport(GetPixelWidth()));
    }

    private void TrackUserPointerDown(Point point)
    {
        _plotMouseDownPoint = point;
        _hasReportedViewportChangeForCurrentDrag = false;
    }

    private void ScheduleOnlineViewportInteraction()
    {
        if (_onlineViewportChangePending) return;
        _onlineViewportChangePending = true;
        // Inspect limits after ScottPlot handles input, before the next background append.
        Dispatcher.BeginInvoke(ProcessOnlineViewportInteraction, DispatcherPriority.Input);
    }

    private bool CommitPendingOnlineInteraction()
    {
        if (!_onlineViewportChangePending || _adapter is null) return false;
        var previous = _lastRenderedViewport;
        ProcessOnlineViewportInteraction();
        return !HasSameTimeRange(previous, _adapter.GetCurrentViewport(GetPixelWidth()));
    }

    private void ProcessOnlineViewportInteraction()
    {
        _onlineViewportChangePending = false;
        if (!_onlineActive || _adapter is null) return;
        var viewport = _adapter.GetCurrentViewport(GetPixelWidth());
        var ranges = _adapter.CaptureYRanges();
        var changed = ranges.Where(entry => !entry.Key.IsOverlay &&
            _lastOnlineYRanges is not null &&
            _lastOnlineYRanges.TryGetValue(entry.Key, out var previous) &&
            (entry.Value.Min != previous.Min || entry.Value.Max != previous.Max))
            .ToDictionary(entry => entry.Key, entry => entry.Value);
        _controller.ApplyPreservedYAxisRanges(changed);
        if (changed.Count > 0) RefreshSignalItems(resetValues: false);
        var xChanged = !HasSameTimeRange(_lastRenderedViewport, viewport);
        RememberOnlineViewport();
        if (xChanged) UserViewportChanged?.Invoke(this, EventArgs.Empty);
        _adapter.RefreshOnlineViewport();
    }

    private void RememberOnlineViewport()
    {
        if (!_onlineActive || _adapter is null) return;
        _lastRenderedViewport = _adapter.GetCurrentViewport(GetPixelWidth());
        _lastOnlineYRanges = _adapter.CaptureYRanges();
    }

    private static bool IsAnyMouseButtonPressed(MouseEventArgs e) =>
        e.LeftButton == MouseButtonState.Pressed ||
        e.RightButton == MouseButtonState.Pressed ||
        e.MiddleButton == MouseButtonState.Pressed ||
        e.XButton1 == MouseButtonState.Pressed ||
        e.XButton2 == MouseButtonState.Pressed;

    private void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        if (_onlineActive)
        {
            if (_onlineViewportChangePending) ProcessOnlineViewportInteraction();
            _adapter?.RefreshOnlineViewport();
            return;
        }
        RenderCurrentViewport(
            preserveYRanges: true,
            commitPreservedYAxisRangesWhenXUnchanged: true);
    }

    private void ResetAndRender(bool preserveYRanges)
    {
        if (_adapter is null)
        {
            return;
        }

        var yRanges = preserveYRanges
            ? _adapter.CaptureYRanges()
            : null;
        if (_onlineActive && _onlineSnapshotProvider is not null)
        {
            var samples = _onlineSnapshotProvider().Samples;
            if (samples.Count > 0)
            {
                var start = samples[0].TimeSeconds;
                var end = samples[^1].TimeSeconds;
                var padding = start == end ? 1d : 0d;
                Render(new ChartWorkspaceViewport(
                    start - padding, end + padding, GetPixelWidth()),
                    yRanges, applyPreservedYAxisRanges: false);
                return;
            }
            if (_onlineTimeAnchor is { } anchor)
            {
                Render(new ChartWorkspaceViewport(anchor.DeviceStartSeconds - 60,
                    anchor.DeviceStartSeconds, GetPixelWidth()),
                    yRanges, applyPreservedYAxisRanges: false);
                return;
            }
        }
        var viewport = _controller.GetFullTimeViewport(GetPixelWidth());
        Render(
            viewport,
            yRanges,
            applyPreservedYAxisRanges: false);
    }

    private void RenderCurrentViewport(
        bool preserveYRanges,
        bool commitPreservedYAxisRangesWhenXUnchanged = false)
    {
        if (_adapter is null)
        {
            return;
        }

        var viewport = _adapter.GetCurrentViewport(GetPixelWidth());
        var yRanges = preserveYRanges
            ? _adapter.CaptureYRanges()
            : null;
        Render(
            viewport,
            yRanges,
            commitPreservedYAxisRangesWhenXUnchanged &&
                HasSameTimeRange(_lastRenderedViewport, viewport));
    }

    private void Render(
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges,
        bool applyPreservedYAxisRanges,
        bool fitAutoYAxisToViewport = false,
        bool overrideManualYAxisRanges = false)
    {
        if (_adapter is null)
        {
            return;
        }

        if (_onlineActive)
        {
            if (applyPreservedYAxisRanges &&
                _controller.Mode == ChartDisplayMode.Overlay)
            {
                _controller.ApplyPreservedYAxisRanges(preservedYRanges);
                RefreshSignalItems(resetValues: false);
            }
            RefreshOnlineStructure(viewport, preservedYRanges,
                fitAutoYAxisToViewport, overrideManualYAxisRanges);
            return;
        }

        if (applyPreservedYAxisRanges &&
            _controller.Mode == ChartDisplayMode.Overlay)
        {
            _controller.ApplyPreservedYAxisRanges(preservedYRanges);
            RefreshSignalItems(resetValues: false);
        }

        var snapshot = _controller.BuildSnapshot(
            viewport,
            fitAutoYAxisToViewport,
            overrideManualYAxisRanges,
            includeHiddenSeries: true);
        HasInconsistentUnits = snapshot.HasInconsistentUnits;
        Diagnostics = snapshot.Diagnostics;
        UnitWarningText.Visibility =
            snapshot.Mode == ChartDisplayMode.Overlay &&
            snapshot.HasInconsistentUnits
                ? Visibility.Visible
                : Visibility.Collapsed;
        MeasurementCursorStatusText.Visibility = _measurementCursorEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        MeasurementCursorHelpText.Visibility = _measurementCursorEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        DiagnosticText.Text = snapshot.Diagnostics.Count == 0
            ? string.Empty
            : F(
                "Chart.DiagnosticsFormat",
                "未显示 {0} 个异常信号",
                snapshot.Diagnostics.Count);
        _adapter.Render(snapshot, viewport, preservedYRanges);
        if (_measurementCursorEnabled)
        {
            RefreshMeasurementCursorValues();
        }

        _lastRenderedViewport = viewport;
    }

    private void Render(
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges,
        bool applyPreservedYAxisRanges)
    {
        Render(
            viewport,
            preservedYRanges,
            applyPreservedYAxisRanges,
            fitAutoYAxisToViewport: false,
            overrideManualYAxisRanges: false);
    }

    private void RenderLive(
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges,
        bool fitAutoYAxisToViewport,
        bool overrideManualYAxisRanges)
    {
        if (_adapter is null)
        {
            return;
        }

        var snapshot = _controller.BuildSnapshot(
            viewport,
            fitAutoYAxisToViewport,
            overrideManualYAxisRanges,
            includeHiddenSeries: true);
        HasInconsistentUnits = snapshot.HasInconsistentUnits;
        Diagnostics = snapshot.Diagnostics;
        UnitWarningText.Visibility =
            snapshot.Mode == ChartDisplayMode.Overlay &&
            snapshot.HasInconsistentUnits
                ? Visibility.Visible
                : Visibility.Collapsed;
        DiagnosticText.Text = snapshot.Diagnostics.Count == 0
            ? string.Empty
            : F(
                "Chart.DiagnosticsFormat",
                "未显示 {0} 个异常信号",
                snapshot.Diagnostics.Count);
        _adapter.RenderLive(snapshot, viewport, preservedYRanges);
        if (_measurementCursorEnabled)
        {
            RefreshMeasurementCursorValues();
        }

        _lastRenderedViewport = viewport;
    }

    private void StatisticsToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (_onlineActive && sender is Border border)
            border.GetBindingExpression(ToolTipProperty)?.UpdateTarget();
    }

    private void RefreshSignalItems(bool resetValues)
    {
        _isRefreshingSignalItems = true;
        try
        {
            var existingItems =
                new Dictionary<ChartSeriesKey, ChartSignalValueItem>(_signalItemsByKey);
            _signalItems.Clear();
            _signalItemsByKey.Clear();

            foreach (var legend in _controller.LegendItems)
            {
                var item = !resetValues && existingItems.TryGetValue(legend.Key, out var existing)
                    ? existing
                    : new ChartSignalValueItem(legend);
                item.ApplyLegend(legend);
                item.OnlineStatistics = _onlineActive ? () => _controller.ReadStatistics(item.Key) : null;
                item.SetYAxisButtonVisibility(_controller.Mode == ChartDisplayMode.Overlay);
                item.ApplyYAxisRange(
                    _controller.GetYAxisRange(legend.Key),
                    _controller.VisibleYAxisKeys.Contains(legend.Key));
                item.ApplyLineWidth(_controller.GetLineWidth(legend.Key));
                item.SetMeasurementVisibility(_measurementCursorEnabled);
                _signalItems.Add(item);
                _signalItemsByKey.Add(item.Key, item);
            }

            var visibleAlignmentItems = _signalItems
                .Where(item => item.IsVisible)
                .ToArray();
            YAxisTickReferenceComboBox.ItemsSource = visibleAlignmentItems;
            YAxisTickReferenceComboBox.SelectedItem =
                visibleAlignmentItems.FirstOrDefault(item => item.IsYAxisAlignmentReference);
            YAxisTickAlignmentItemsControl.ItemsSource = visibleAlignmentItems;
            var alignmentEnabled = _controller.Mode == ChartDisplayMode.Overlay;
            YAxisTickAlignmentButton.IsEnabled = alignmentEnabled;
            ApplyYAxisTickAlignmentButton.IsEnabled = alignmentEnabled;
            ClearYAxisTickAlignmentButton.IsEnabled = alignmentEnabled;
            if (!alignmentEnabled)
            {
                YAxisTickAlignmentPopup.IsOpen = false;
            }
        }
        finally
        {
            _isRefreshingSignalItems = false;
        }
    }

    private void UpdateCursorValues(IReadOnlyList<ChartCursorSample> samples)
    {
        foreach (var sample in samples)
        {
            if (_signalItemsByKey.TryGetValue(sample.Source.Key, out var item))
            {
                item.UpdateValue((_onlineActive || _relativeTimeDisplay)
                    ? sample with { TimeText = FormatCursorTime(sample.TimestampSeconds) }
                    : sample);
            }
        }
    }

    private void UpdateLatestValues() =>
        UpdateCursorValues(_controller.GetLatestSamples());

    private void UpdateMeasurementCursor(double timestampSeconds)
    {
        if (!_cursorASeconds.HasValue ||
            _cursorBSeconds.HasValue)
        {
            _cursorASeconds = timestampSeconds;
            _cursorBSeconds = null;
        }
        else
        {
            _cursorBSeconds = timestampSeconds;
        }

        var measurement = _controller.GetDualCursorMeasurement(
            _cursorASeconds,
            _cursorBSeconds);
        MeasurementCursorStatusText.Text =
            $"A: {FormatCursorTime(_cursorASeconds)}   " +
            $"B: {FormatCursorTime(_cursorBSeconds)}   " +
            $"ΔT: {FormatMeasurementDelta(measurement.DeltaTimeText)}";
        _adapter?.ShowMeasurementCursors(_cursorASeconds, _cursorBSeconds);
        foreach (var series in measurement.Series)
        {
            if (_signalItemsByKey.TryGetValue(series.Key, out var item))
            {
                item.UpdateDualCursorValue(series);
            }
        }
    }

    private void InitializeMeasurementCursors()
    {
        if (_adapter is null)
        {
            return;
        }

        var viewport = _adapter.GetCurrentViewport(GetPixelWidth());
        var width = viewport.EndSeconds - viewport.StartSeconds;
        if (width <= 0 || !double.IsFinite(width))
        {
            viewport = _controller.GetFullTimeViewport(GetPixelWidth());
            width = viewport.EndSeconds - viewport.StartSeconds;
        }

        _cursorASeconds = viewport.StartSeconds + width / 3d;
        _cursorBSeconds = viewport.StartSeconds + width * 2d / 3d;
    }

    private void RefreshMeasurementCursorValues(bool updatePlot = true)
    {
        var measurement = _controller.GetDualCursorMeasurement(
            _cursorASeconds,
            _cursorBSeconds);
        MeasurementCursorStatusText.Text =
            $"A: {FormatCursorTime(_cursorASeconds)}   " +
            $"B: {FormatCursorTime(_cursorBSeconds)}   " +
            $"ΔT: {FormatMeasurementDelta(measurement.DeltaTimeText)}";
        if (updatePlot)
        {
            _adapter?.ShowMeasurementCursors(_cursorASeconds, _cursorBSeconds);
        }
        foreach (var series in measurement.Series)
        {
            if (_signalItemsByKey.TryGetValue(series.Key, out var item))
            {
                item.UpdateDualCursorValue(series);
            }
        }
    }

    private void ClearMeasurementCursorValues(bool clearLatestHoverValue)
    {
        if (_isDraggingMeasurementCursor)
        {
            EndMeasurementCursorDrag(releaseMouseCapture: true);
        }

        _cursorASeconds = null;
        _cursorBSeconds = null;
        foreach (var item in _signalItems)
        {
            if (clearLatestHoverValue)
            {
                item.ClearValue();
            }
            else
            {
                item.ClearDualCursorValue();
            }
        }

        MeasurementCursorStatusText.Text = "A: --   B: --   ΔT: --";
        _adapter?.HideMeasurementCursors();
    }

    private int GetPixelWidth() =>
        Math.Max(1, (int)Math.Round(PlotControl.ActualWidth));

    private static string FormatExportLegendLabel(ChartLegendItem item)
    {
        var baseLabel = string.IsNullOrWhiteSpace(item.Unit)
            ? item.DisplayName
            : $"{item.DisplayName} ({item.Unit})";
        if (item.YAxisTickAlignment is not { IsParticipant: true } alignment)
        {
            return baseLabel;
        }

        var alignmentText = LocalizationRuntime.FormatOrFallback(
            "Chart.YAxisAlignment.ExportFormat",
            "刻度对齐 {0}",
            new object[] { FormatValue(alignment.Value) });
        return $"{baseLabel} - {alignmentText}";
    }

    private static string FormatValue(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.0005
            ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);

    private string FormatCursorTime(double? seconds)
    {
        if (!seconds.HasValue) return "--";
        if (_relativeTimeDisplay) return seconds.Value.ToString("0.################", CultureInfo.CurrentCulture) + " s";
        if (!_onlineActive) return ChartTimeFormatter.FormatTimestamp(seconds.Value);
        if (_onlineCalendarTime) return _onlineTimeAnchor?.FormatTimestamp(seconds.Value) ?? "--";
        return seconds.Value.ToString("0.###", CultureInfo.CurrentCulture) + " s";
    }

    private string FormatMeasurementDelta(string fallback) => _relativeTimeDisplay && _cursorASeconds is { } start && _cursorBSeconds is { } end
        ? (end - start).ToString("0.################", CultureInfo.CurrentCulture) + " s" : fallback;

    public void SetMeasurementInterval(double start, double end)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || end < start) throw new ArgumentOutOfRangeException(nameof(start));
        MeasurementCursorToggleButton.IsChecked = true;
        _cursorASeconds = start; _cursorBSeconds = end;
        RefreshMeasurementCursorValues();
    }

    private static bool HasSameTimeRange(
        ChartWorkspaceViewport? previous,
        ChartWorkspaceViewport current)
    {
        if (previous is null)
        {
            return false;
        }

        return ApproximatelyEquals(previous.StartSeconds, current.StartSeconds) &&
            ApproximatelyEquals(previous.EndSeconds, current.EndSeconds);
    }

    private static bool ApproximatelyEquals(double left, double right)
    {
        var tolerance = Math.Max(1d, Math.Max(Math.Abs(left), Math.Abs(right))) * 1e-9;
        return Math.Abs(left - right) <= tolerance;
    }
}
