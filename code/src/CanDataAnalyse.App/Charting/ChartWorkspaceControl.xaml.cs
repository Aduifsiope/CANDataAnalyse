using System.Collections.ObjectModel;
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
    private bool _isLoaded;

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
    }

    public bool HasInconsistentUnits { get; private set; }

    public IReadOnlyList<ChartSeriesDiagnostic> Diagnostics { get; private set; } =
        Array.Empty<ChartSeriesDiagnostic>();

    public event EventHandler? ExportAvailabilityChanged;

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
            ResetAndRender();
        }

        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetMode(ChartDisplayMode mode)
    {
        _controller.SetMode(mode);
        OverlayModeButton.IsChecked = mode == ChartDisplayMode.Overlay;
        StackedModeButton.IsChecked = mode == ChartDisplayMode.StackedSignals;
        if (_isLoaded)
        {
            RenderCurrentViewport(preserveYRanges: false);
        }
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

        _adapter.SavePng(path, options.Width, options.Height);
    }

    private void ChartWorkspaceControl_Loaded(object sender, RoutedEventArgs e)
    {
        _adapter = new ScottPlotChartAdapter(PlotControl);
        _isLoaded = true;
        ResetAndRender();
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

    private void SignalButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChartSignalValueItem item })
        {
            return;
        }

        _controller.ToggleVisibility(item.Key);
        RefreshSignalItems(resetValues: false);
        ResetAndRender();
        ExportAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ResetView_Click(object sender, RoutedEventArgs e) => ResetAndRender();

    private void PlotControl_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ResetAndRender();
    }

    private void PlotControl_MouseWheel(object sender, MouseWheelEventArgs e) =>
        ScheduleViewportRefresh();

    private void PlotControl_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ScheduleViewportRefresh();

    private void PlotControl_PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 || _adapter is null)
        {
            return;
        }

        var point = e.GetPosition(PlotControl);
        var pixel = PlotControl.GetPlotPixelPosition(e);
        _selectionPlot = _adapter.GetPlotAtPixel(pixel);
        if (_selectionPlot is null)
        {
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
            ScheduleViewportRefresh();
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
            ScheduleViewportRefresh,
            DispatcherPriority.Background);
    }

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

    private void ScheduleViewportRefresh()
    {
        if (!_isLoaded)
        {
            return;
        }

        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        RenderCurrentViewport(preserveYRanges: true);
    }

    private void ResetAndRender()
    {
        if (_adapter is null)
        {
            return;
        }

        var viewport = _controller.GetResetViewport(GetPixelWidth());
        Render(viewport, preservedYRanges: null);
    }

    private void RenderCurrentViewport(bool preserveYRanges)
    {
        if (_adapter is null)
        {
            return;
        }

        var viewport = _adapter.GetCurrentViewport(GetPixelWidth());
        var yRanges = preserveYRanges
            ? _adapter.CaptureYRanges()
            : null;
        Render(viewport, yRanges);
    }

    private void Render(
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        if (_adapter is null)
        {
            return;
        }

        var snapshot = _controller.BuildSnapshot(viewport);
        HasInconsistentUnits = snapshot.HasInconsistentUnits;
        Diagnostics = snapshot.Diagnostics;
        UnitWarningText.Visibility =
            snapshot.Mode == ChartDisplayMode.Overlay && snapshot.HasInconsistentUnits
                ? Visibility.Visible
                : Visibility.Collapsed;
        DiagnosticText.Text = snapshot.Diagnostics.Count == 0
            ? string.Empty
            : $"未显示 {snapshot.Diagnostics.Count} 个异常信号";
        _adapter.Render(snapshot, viewport, preservedYRanges);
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

    private int GetPixelWidth() =>
        Math.Max(1, (int)Math.Round(PlotControl.ActualWidth));

}
