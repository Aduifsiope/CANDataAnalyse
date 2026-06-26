using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Exporting;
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
    private ChartWorkspaceViewport? _lastRenderedViewport;

    public ChartWorkspaceControl()
    {
        InitializeComponent();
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

    public bool HasInconsistentUnits { get; private set; }

    public IReadOnlyList<ChartSeriesDiagnostic> Diagnostics { get; private set; } =
        Array.Empty<ChartSeriesDiagnostic>();

    public event EventHandler? ExportAvailabilityChanged;

    public event EventHandler? UserViewportChanged;

    public bool HasVisibleSeries => _controller.HasVisibleSeries;

    public Size PlotPixelSize => PngExportPixelSize.Calculate(
        new Size(PlotControl.ActualWidth, PlotControl.ActualHeight),
        VisualTreeHelper.GetDpi(PlotControl));

    public void SetSources(IEnumerable<ChartSeriesSource> sources)
    {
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
        _controller.SetSources(sources);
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

    public void ExportPng(string path, PngExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!HasVisibleSeries)
        {
            throw new InvalidOperationException("当前没有可导出的可见曲线。");
        }

        if (_adapter is null)
        {
            throw new InvalidOperationException("曲线控件尚未完成初始化。");
        }

        var legendLayout = PngExportLegendLayout.Create(
            options.Width,
            _controller.LegendItems
                .Where(item => item.IsVisible)
                .Select(item => new PngExportLegendItem(
                    FormatExportLegendLabel(item),
                    item.Color)));
        var chartHeight = options.Height - legendLayout.Height;
        if (chartHeight <= 0)
        {
            throw new InvalidOperationException(
                "导出图例无法完整放下，请隐藏部分曲线后重试。");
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
        _adapter = new ScottPlotChartAdapter(PlotControl);
        _isLoaded = true;
        ResetAndRender(preserveYRanges: false);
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
        ClearMeasurementCursorValues(clearLatestHoverValue: false);
        if (!_measurementCursorEnabled)
        {
            _adapter?.HideMeasurementCursors();
        }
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
        ResetAndRender(preserveYRanges: false);
        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FitXAxis_Click(object sender, RoutedEventArgs e) =>
        ResetAndRender(preserveYRanges: true);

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
            DiagnosticText.Text = _controller.LastYAxisToggleError ?? "无法显示更多 Y 轴。";
            return;
        }

        DiagnosticText.Text = string.Empty;
        RefreshSignalItems(resetValues: false);
        RenderCurrentViewport(
            preserveYRanges: true,
            commitPreservedYAxisRangesWhenXUnchanged: false);
    }

    private void PlotControl_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ResetView_Click(sender, e);
    }

    private void PlotControl_MouseWheel(object sender, MouseWheelEventArgs e)
    {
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
            UserViewportChanged?.Invoke(this, EventArgs.Empty);
        }

        _selectionPlot = null;
        e.Handled = true;
    }

    private void PlotControl_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_selectionStart is not null)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                if (_measurementCursorEnabled && _adapter is not null)
                {
                    var pixel = PlotControl.GetPlotPixelPosition(e);
                    var activePlot = _adapter.GetPlotAtPixel(pixel);
                    if (activePlot is not null)
                    {
                        _plotMouseDownPoint = null;
                        var coordinates = _adapter.GetCoordinates(activePlot, pixel);
                        UpdateMeasurementCursor(coordinates.X);
                        return;
                    }
                }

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
            _hasReportedViewportChangeForCurrentDrag)
        {
            return false;
        }

        if (Math.Abs(currentPoint.X - _plotMouseDownPoint.Value.X) < 4 &&
            Math.Abs(currentPoint.Y - _plotMouseDownPoint.Value.Y) < 4)
        {
            return false;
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

    private static bool IsAnyMouseButtonPressed(MouseEventArgs e) =>
        e.LeftButton == MouseButtonState.Pressed ||
        e.RightButton == MouseButtonState.Pressed ||
        e.MiddleButton == MouseButtonState.Pressed ||
        e.XButton1 == MouseButtonState.Pressed ||
        e.XButton2 == MouseButtonState.Pressed;

    private void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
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

        if (applyPreservedYAxisRanges &&
            _controller.Mode == ChartDisplayMode.Overlay)
        {
            _controller.ApplyPreservedYAxisRanges(preservedYRanges);
            RefreshSignalItems(resetValues: false);
        }

        var snapshot = _controller.BuildSnapshot(
            viewport,
            fitAutoYAxisToViewport,
            overrideManualYAxisRanges);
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
            : $"未显示 {snapshot.Diagnostics.Count} 个异常信号";
        _adapter.Render(snapshot, viewport, preservedYRanges);
        if (_measurementCursorEnabled)
        {
            _adapter.ShowMeasurementCursors(_cursorASeconds, _cursorBSeconds);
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
            overrideManualYAxisRanges);
        HasInconsistentUnits = snapshot.HasInconsistentUnits;
        Diagnostics = snapshot.Diagnostics;
        UnitWarningText.Visibility =
            snapshot.Mode == ChartDisplayMode.Overlay &&
            snapshot.HasInconsistentUnits
                ? Visibility.Visible
                : Visibility.Collapsed;
        DiagnosticText.Text = snapshot.Diagnostics.Count == 0
            ? string.Empty
            : $"未显示 {snapshot.Diagnostics.Count} 个异常信号";
        _adapter.RenderLive(snapshot, viewport, preservedYRanges);
        if (_measurementCursorEnabled)
        {
            _adapter.ShowMeasurementCursors(_cursorASeconds, _cursorBSeconds);
        }

        _lastRenderedViewport = viewport;
    }

    private void RefreshSignalItems(bool resetValues)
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
            item.SetYAxisButtonVisibility(_controller.Mode == ChartDisplayMode.Overlay);
            item.ApplyYAxisRange(
                _controller.GetYAxisRange(legend.Key),
                _controller.VisibleYAxisKeys.Contains(legend.Key));
            _signalItems.Add(item);
            _signalItemsByKey.Add(item.Key, item);
        }
    }

    private void UpdateCursorValues(IReadOnlyList<ChartCursorSample> samples)
    {
        foreach (var sample in samples)
        {
            if (_signalItemsByKey.TryGetValue(sample.Source.Key, out var item))
            {
                item.UpdateValue(sample);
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
            $"ΔT: {measurement.DeltaTimeText}";
        _adapter?.ShowMeasurementCursors(_cursorASeconds, _cursorBSeconds);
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

    private static string FormatExportLegendLabel(ChartLegendItem item) =>
        string.IsNullOrWhiteSpace(item.Unit)
            ? item.DisplayName
            : $"{item.DisplayName} ({item.Unit})";

    private static string FormatCursorTime(double? seconds) =>
        seconds.HasValue
            ? ChartTimeFormatter.Format(seconds.Value)
            : "--";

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
