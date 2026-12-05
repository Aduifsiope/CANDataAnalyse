using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.Charting;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.TickGenerators;
using ScottPlot.WPF;

namespace CanDataAnalyse.App.Charting;

public sealed class ScottPlotChartAdapter
{
    private const int MarkerSpacingPixels = 12;
    private const int MaximumOnlineSegmentSamples = 262_144;
    private const float MarkerLineClearancePixels = 4;
    private const double AlignmentAnchorFractionFromBottom = 0.44d;
    private const double MinimumTickCountAroundAnchor = 8d;
    private const int MinimumReadableAlignedTickCount = 7;
    private const int MaximumAlignedTickCount = 240;

    private readonly WpfPlot _plotControl;
    private readonly Dictionary<Plot, ChartDisplaySeries?> _seriesByPlot = new();
    private readonly Dictionary<ChartSeriesKey, (Plot Plot, IYAxis Axis)> _overlayAxesBySeries = new();
    private readonly Dictionary<ChartSeriesKey, SignalXY> _signalPlotsBySeries = new();
    private readonly Dictionary<ChartSeriesKey, DataLogger> _liveLoggersBySeries = new();
    private readonly Dictionary<ChartSeriesKey, LiveSeriesState> _liveStateBySeries = new();
    private readonly Dictionary<ChartSeriesKey, MarkerSeries> _markerSeriesByKey = new();
    private readonly Dictionary<ChartSeriesKey, OnlineSeriesRenderState> _onlineSeries = new();
    private readonly Dictionary<Plot, Crosshair> _crosshairs = new();
    private readonly Dictionary<Plot, (VerticalLine CursorA, VerticalLine CursorB)> _measurementLines = new();
    private Plot? _measurementDragPlot;
    private VerticalLine? _measurementLineBeingDragged;
    private bool _onlineRelativeTime;
    private bool _onlineCalendarTime;
    private OnlineChartTimeAnchor? _onlineTimeAnchor;

    public void SetOnlineRelativeTime(bool enabled)
    {
        _onlineRelativeTime = enabled;
        if (!enabled)
        {
            _onlineSeries.Clear();
            _onlineCalendarTime = false;
            _onlineTimeAnchor = null;
        }
    }

    public void SetOnlineTimeAnchor(OnlineChartTimeAnchor? anchor)
    {
        if (_onlineCalendarTime && _onlineTimeAnchor == anchor) return;
        _onlineCalendarTime = true;
        _onlineTimeAnchor = anchor;
        if (_onlineRelativeTime) RefreshOnlineViewport();
    }

    public void ResetOnlineSamples(
        IReadOnlyList<OnlineSignalSample> samples,
        Func<ChartSeriesKey, bool>? mayExpandYAxis = null)
    {
        _onlineSeries.Clear();
        foreach (var (key, logger) in _liveLoggersBySeries)
        {
            logger.Data.Clear();
            logger.ManageAxisLimits = false;
            var plot = _overlayAxesBySeries.TryGetValue(key, out var axis)
                ? axis.Plot
                : _seriesByPlot.First(entry => entry.Value?.Source.Key == key).Key;
            var marker = CreateOnlineMarker(plot, logger);
            _onlineSeries[key] = new OnlineSeriesRenderState(
                key, plot, new List<OnlineSegment> { new(logger, marker) }, logger.IsVisible);
        }
        AppendOnlineSamples(samples, followLatest: false,
            mayExpandYAxis: mayExpandYAxis, refresh: false);
        UpdateOnlineMarkerVisibility(GetCurrentViewport(GetPlotPixelWidth()));
        _plotControl.Refresh();
    }

    public void AppendOnlineSamples(
        IReadOnlyList<OnlineSignalSample> samples,
        bool followLatest,
        Func<ChartSeriesKey, bool>? mayExpandYAxis = null,
        bool refresh = true)
    {
        double? latest = null;
        foreach (var sample in samples)
        {
            var key = ChartSeriesKey.From(sample.Signal);
            if (!_onlineSeries.TryGetValue(key, out var state)) continue;
            if (state.LastTime.HasValue && sample.TimeSeconds < state.LastTime.Value)
                continue;
            var segment = state.Segments[^1];
            if (state.LastTime.HasValue && sample.TimeSeconds - state.LastTime.Value > 2)
            {
                segment.Line.Add(state.LastTime.Value + 2, state.LastValue);
                segment = AddOnlineSegment(state);
            }
            else if (segment.Samples.Count >= MaximumOnlineSegmentSamples)
            {
                segment = AddOnlineSegment(state);
                segment.Line.Add(state.LastTime!.Value, state.LastValue);
                segment.BridgeCoordinateCount = 1;
                segment.BridgeSequence = state.LastSequence;
            }
            segment.Line.Add(sample.TimeSeconds, sample.Value);
            segment.Marker.Add(sample.TimeSeconds, sample.Value);
            segment.Samples.Enqueue(sample);
            state.ReadSource = null;
            state.LastTime = sample.TimeSeconds;
            state.LastValue = sample.Value;
            state.LastSequence = sample.SessionSequence;
            latest = latest.HasValue
                ? Math.Max(latest.Value, sample.TimeSeconds)
                : sample.TimeSeconds;
            var yAxis = segment.Line.Axes.YAxis;
            var range = yAxis.Range;
            if ((mayExpandYAxis is null || mayExpandYAxis(key)) &&
                (sample.Value < range.Min || sample.Value > range.Max))
            {
                var margin = Math.Max(0.5, Math.Abs(sample.Value) * 0.05);
                yAxis.Range.Set(
                    Math.Min(range.Min, sample.Value - margin),
                    Math.Max(range.Max, sample.Value + margin));
            }
        }
        if (followLatest && latest.HasValue)
        {
            SetOnlineLatestX(latest.Value);
        }
        if (refresh && samples.Count > 0)
        {
            UpdateOnlineMarkerVisibility(GetCurrentViewport(GetPlotPixelWidth()));
            _plotControl.Refresh();
        }
    }

    public void TrimOnlineBefore(long firstRetainedSequence)
    {
        foreach (var state in _onlineSeries.Values)
        {
            for (var index = state.Segments.Count - 1; index >= 0; index--)
            {
                var segment = state.Segments[index];
                var removed = 0;
                while (segment.Samples.TryPeek(out var head) && head.SessionSequence < firstRetainedSequence)
                {
                    segment.Samples.Dequeue();
                    state.ReadSource = null;
                    removed++;
                }
                if (segment.BridgeCoordinateCount > 0 &&
                    segment.BridgeSequence < firstRetainedSequence)
                {
                    segment.Line.Data.Coordinates.RemoveRange(0, segment.BridgeCoordinateCount);
                    segment.BridgeCoordinateCount = 0;
                }
                if (segment.Samples.Count == 0 && index < state.Segments.Count - 1)
                {
                    state.Plot.Remove(segment.Line);
                    state.Plot.Remove(segment.Marker);
                    state.Segments.RemoveAt(index);
                }
                else if (removed > 0)
                {
                    segment.Line.Data.Coordinates.RemoveRange(0, removed);
                    segment.Marker.Data.Coordinates.RemoveRange(0, removed);
                }
            }
            if (state.Segments.All(segment => segment.Samples.Count == 0))
            {
                state.LastTime = null;
                state.LastValue = 0;
                state.LastSequence = 0;
                foreach (var segment in state.Segments)
                {
                    segment.Line.Data.Clear();
                    segment.Marker.Data.Clear();
                }
            }
        }
    }

    public void RefreshOnlineViewport()
    {
        var viewport = GetCurrentViewport(GetPlotPixelWidth());
        foreach (var plot in Plots) ConfigureTimeAxis(plot, viewport);
        UpdateOnlineMarkerVisibility(viewport);
        _plotControl.Refresh();
    }

    public void FollowOnlineLatest()
    {
        var latest = _onlineSeries.Values.Select(state => state.LastTime).Max();
        if (latest.HasValue) SetOnlineLatestX(latest.Value);
        RefreshOnlineViewport();
    }

    private void SetOnlineLatestX(double latest)
    {
        foreach (var plot in Plots)
        {
            plot.Axes.SetLimitsX(latest - 60, latest);
            ConfigureTimeAxis(plot, new ChartWorkspaceViewport(
                latest - 60, latest, GetPlotPixelWidth()));
        }
    }

    private OnlineSegment AddOnlineSegment(OnlineSeriesRenderState state)
    {
        var previous = state.Segments[^1].Line;
        var line = state.Plot.Add.DataLogger();
        line.LineStyle.AntiAlias = previous.LineStyle.AntiAlias;
        line.Color = previous.Color;
        line.LineWidth = previous.LineWidth;
        line.ConnectStyle = ConnectStyle.StepHorizontal;
        line.MarkerSize = 0;
        line.ManageAxisLimits = false;
        line.Axes.YAxis = previous.Axes.YAxis;
        line.IsVisible = state.UserVisible;
        var marker = CreateOnlineMarker(state.Plot, line);
        var segment = new OnlineSegment(line, marker);
        state.Segments.Add(segment);
        _liveLoggersBySeries[state.Key] = line;
        return segment;
    }

    private static DataLogger CreateOnlineMarker(Plot plot, DataLogger line)
    {
        var marker = plot.Add.DataLogger();
        marker.Color = line.Color;
        marker.LineWidth = 0;
        marker.MarkerSize = 4;
        marker.Axes.YAxis = line.Axes.YAxis;
        marker.ManageAxisLimits = false;
        marker.IsVisible = false;
        return marker;
    }

    private void UpdateOnlineMarkerVisibility(ChartWorkspaceViewport viewport)
    {
        foreach (var state in _onlineSeries.Values)
        {
            var visibleCount = state.Segments.Sum(segment =>
            {
                var points = segment.Marker.Data.Coordinates;
                return UpperBoundOnline(points, viewport.EndSeconds) -
                    LowerBoundOnline(points, viewport.StartSeconds);
            });
            var visible = visibleCount > 0 && visibleCount <=
                Math.Max(1, viewport.PixelWidth / MarkerSpacingPixels);
            foreach (var segment in state.Segments)
            {
                var points = segment.Line.Data.Coordinates;
                var intersects = points.Count > 0 &&
                    points[0].X <= viewport.EndSeconds &&
                    points[^1].X >= viewport.StartSeconds;
                segment.Line.IsVisible = state.UserVisible && intersects;
                segment.Marker.IsVisible = segment.Line.IsVisible && visible;
            }
        }
    }

    private int GetPlotPixelWidth() => Math.Max(1, (int)_plotControl.ActualWidth);

    private static int LowerBoundOnline(IReadOnlyList<Coordinates> points, double x)
    {
        var low = 0;
        var high = points.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (points[middle].X < x) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static int UpperBoundOnline(IReadOnlyList<Coordinates> points, double x)
    {
        var low = 0;
        var high = points.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (points[middle].X <= x) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    internal ChartSeriesSource ResolveReadSource(ChartSeriesSource source)
    {
        if (!_onlineSeries.TryGetValue(source.Key, out var state)) return source;
        if (state.ReadSource is not null) return state.ReadSource;
        var samples = state.Segments.SelectMany(segment => segment.Samples).ToArray();
        return state.ReadSource = new ChartSeriesSource(new CanDataAnalyse.Core.SignalDecoding.SignalTimeSeries(
            source.Series.Signal, samples.Select(s => s.TimeSeconds), samples.Select(s => s.Value),
            samples.Select(s => s.RawValue)), source.ValueDescriptions);
    }

    private sealed class OnlineSeriesRenderState
    {
        public OnlineSeriesRenderState(ChartSeriesKey key, Plot plot,
            List<OnlineSegment> segments, bool userVisible)
        {
            Plot = plot;
            Key = key;
            Segments = segments;
            UserVisible = userVisible;
        }

        public ChartSeriesKey Key { get; }
        public ChartSeriesSource? ReadSource { get; set; }
        public Plot Plot { get; }
        public List<OnlineSegment> Segments { get; }
        public bool UserVisible { get; set; }
        public double? LastTime { get; set; }
        public double LastValue { get; set; }
        public long LastSequence { get; set; }
    }

    private sealed class OnlineSegment(DataLogger line, DataLogger marker)
    {
        public DataLogger Line { get; } = line;
        public DataLogger Marker { get; } = marker;
        public Queue<OnlineSignalSample> Samples { get; } = new();
        public int BridgeCoordinateCount { get; set; }
        public long BridgeSequence { get; set; }
    }

    public ScottPlotChartAdapter(WpfPlot plotControl)
    {
        ArgumentNullException.ThrowIfNull(plotControl);
        _plotControl = plotControl;
    }

    public IReadOnlyList<Plot> Plots => _seriesByPlot.Count == 0
        ? Array.Empty<Plot>()
        : _plotControl.Multiplot.GetPlots().ToArray();

    public void RefreshLocalizedText()
    {
        foreach (var (plot, series) in _seriesByPlot)
        {
            if (series is null)
            {
                plot.Title(
                    LocalizationRuntime.GetStringOrFallback(
                        "Chart.Empty",
                        "没有可显示的曲线"));
            }
        }

        _plotControl.Refresh();
    }

    public void Render(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(viewport);

        _seriesByPlot.Clear();
        _overlayAxesBySeries.Clear();
        _signalPlotsBySeries.Clear();
        _liveLoggersBySeries.Clear();
        _liveStateBySeries.Clear();
        _markerSeriesByKey.Clear();
        _crosshairs.Clear();
        _measurementLines.Clear();

        if (snapshot.Series.Count == 0)
        {
            var emptyPlot = new Plot();
            emptyPlot.Title(
                LocalizationRuntime.GetStringOrFallback(
                    "Chart.Empty",
                    "没有可显示的曲线"));
            ConfigurePlot(emptyPlot, _onlineRelativeTime ? viewport : null);
            if (_onlineRelativeTime)
                emptyPlot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            _plotControl.Reset(emptyPlot);
            _seriesByPlot.Add(emptyPlot, null);
            _plotControl.Refresh();
            return;
        }

        if (snapshot.Mode == ChartDisplayMode.Overlay)
        {
            RenderOverlay(snapshot, viewport, preservedYRanges);
        }
        else
        {
            RenderStacked(snapshot, viewport, preservedYRanges);
        }

        UpdateMarkerVisibility(viewport);
    }

    public void RenderLive(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(viewport);

        if (snapshot.Series.Count == 0)
        {
            Render(snapshot, viewport, preservedYRanges);
            return;
        }

        if (_onlineRelativeTime)
        {
            if (snapshot.Mode == ChartDisplayMode.Overlay)
                RenderLiveOverlayFromScratch(snapshot, viewport, preservedYRanges);
            else
                RenderLiveStackedFromScratch(snapshot, viewport, preservedYRanges);
            _plotControl.Refresh();
            return;
        }

        if (snapshot.Mode == ChartDisplayMode.Overlay)
        {
            if (CanUpdateLiveOverlay(snapshot))
            {
                UpdateLiveOverlay(snapshot, viewport, preservedYRanges);
            }
            else
            {
                RenderLiveOverlayFromScratch(snapshot, viewport, preservedYRanges);
            }
        }
        else
        {
            if (CanUpdateLiveStacked(snapshot))
            {
                UpdateLiveStacked(snapshot, viewport, preservedYRanges);
            }
            else
            {
                RenderLiveStackedFromScratch(snapshot, viewport, preservedYRanges);
            }
        }

        _plotControl.Refresh();
    }

    public Plot? GetPlotAtPixel(Pixel pixel)
    {
        if (_plotControl.Multiplot.LastRender is null)
        {
            return Plots.FirstOrDefault();
        }

        return _plotControl.Multiplot.LastRender.GetPlotAtPixel(pixel);
    }

    public Coordinates GetCoordinates(Plot plot, Pixel pixel) =>
        plot.GetCoordinates(pixel, plot.Axes.Bottom, plot.Axes.Left);

    public double? GetXCoordinateAtPixel(double x, double y)
    {
        var pixel = new Pixel((float)x, (float)y);
        var plot = GetPlotAtPixel(pixel) ?? Plots.FirstOrDefault();
        return plot is null
            ? null
            : GetCoordinates(plot, pixel).X;
    }

    public ChartWorkspaceViewport GetCurrentViewport(int pixelWidth)
    {
        var plot = Plots.FirstOrDefault();
        if (plot is null)
        {
            return new ChartWorkspaceViewport(0, 1, Math.Max(1, pixelWidth));
        }

        var limits = plot.Axes.GetLimits();
        return new ChartWorkspaceViewport(
            limits.Left,
            limits.Right,
            Math.Max(1, pixelWidth));
    }

    public IReadOnlyDictionary<ChartPlotKey, CoordinateRange> CaptureYRanges()
    {
        var ranges = new Dictionary<ChartPlotKey, CoordinateRange>();
        foreach (var (plot, series) in _seriesByPlot)
        {
            var key = series is null
                ? ChartPlotKey.Overlay
                : ChartPlotKey.ForSeries(series.Source.Key);
            ranges[key] = plot.Axes.GetLimits().YRange;
        }

        foreach (var (key, value) in _overlayAxesBySeries)
        {
            ranges[ChartPlotKey.ForSeries(key)] =
                value.Plot.Axes.GetLimits(value.Plot.Axes.Bottom, value.Axis).YRange;
        }

        return ranges;
    }

    public void SetRange(Plot plot, CoordinateRect range)
    {
        foreach (var currentPlot in Plots)
        {
            currentPlot.Axes.SetLimitsX(range.Left, range.Right);
        }

        plot.Axes.SetLimitsY(range.Bottom, range.Top);
        _plotControl.Refresh();
    }

    public void UpdateMarkerVisibility(ChartWorkspaceViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);

        if (_onlineSeries.Count > 0)
        {
            UpdateOnlineMarkerVisibility(viewport);
            _plotControl.Refresh();
            return;
        }

        var markerThreshold = Math.Max(1, viewport.PixelWidth / MarkerSpacingPixels);
        foreach (var markerSeries in _markerSeriesByKey.Values)
        {
            var firstVisibleIndex = LowerBound(
                markerSeries.RealTimes,
                viewport.StartSeconds);
            var lastVisibleIndexExclusive = UpperBound(
                markerSeries.RealTimes,
                viewport.EndSeconds);
            var visibleCount = Math.Max(
                0,
                lastVisibleIndexExclusive - firstVisibleIndex);
            var shouldShow = markerSeries.SeriesIsVisible &&
                visibleCount > 0 &&
                visibleCount <= markerThreshold;
            if (visibleCount > 0)
            {
                markerSeries.Marker.MinRenderIndex = firstVisibleIndex;
                markerSeries.Marker.MaxRenderIndex = lastVisibleIndexExclusive - 1;
            }

            markerSeries.Marker.IsVisible = shouldShow;
        }

        _plotControl.Refresh();
    }

    public void ShowCursor(
        double timestampSeconds,
        IReadOnlyList<ChartCursorSample> samples,
        Plot? activePlot,
        double activeY)
    {
        var sampleByKey = samples.ToDictionary(sample => sample.Source.Key);

        foreach (var (plot, crosshair) in _crosshairs)
        {
            crosshair.IsVisible = true;
            crosshair.X = timestampSeconds;

            var series = _seriesByPlot[plot];
            if (series is null)
            {
                crosshair.Y = activeY;
                continue;
            }

            crosshair.Y = sampleByKey.TryGetValue(series.Source.Key, out var sample)
                ? sample.Value
                : activeY;
        }

        _plotControl.Refresh();
    }

    public void HideCursor()
    {
        foreach (var crosshair in _crosshairs.Values)
        {
            crosshair.IsVisible = false;
        }

        _plotControl.Refresh();
    }

    public void ShowMeasurementCursors(double? cursorASeconds, double? cursorBSeconds)
    {
        foreach (var (_, lines) in _measurementLines)
        {
            lines.CursorA.IsVisible = cursorASeconds.HasValue;
            lines.CursorB.IsVisible = cursorBSeconds.HasValue;
            if (cursorASeconds.HasValue)
            {
                lines.CursorA.X = cursorASeconds.Value;
            }

            if (cursorBSeconds.HasValue)
            {
                lines.CursorB.X = cursorBSeconds.Value;
            }
        }

        _plotControl.Refresh();
    }

    public bool SetSeriesVisibility(
        ChartSeriesKey key,
        bool isVisible)
    {
        var found = false;
        var stackedPlotChanged = false;
        if (_signalPlotsBySeries.TryGetValue(key, out var signal))
        {
            signal.IsVisible = isVisible;
            found = true;
        }

        if (_liveLoggersBySeries.TryGetValue(key, out var logger))
        {
            logger.IsVisible = isVisible;
            found = true;
        }

        if (_onlineSeries.TryGetValue(key, out var online))
        {
            online.UserVisible = isVisible;
            foreach (var segment in online.Segments)
            {
                segment.Line.IsVisible = isVisible;
                if (!isVisible) segment.Marker.IsVisible = false;
            }
            found = true;
        }

        if (_markerSeriesByKey.TryGetValue(key, out var markerSeries))
        {
            markerSeries.SeriesIsVisible = isVisible;
            if (!isVisible)
            {
                markerSeries.Marker.IsVisible = false;
            }

            found = true;
        }

        if (!isVisible &&
            _overlayAxesBySeries.TryGetValue(key, out var axisEntry))
        {
            axisEntry.Axis.IsVisible = false;
            found = true;
        }

        if (_overlayAxesBySeries.Count > 0 && !_overlayAxesBySeries.Values.Any(entry => entry.Axis.IsVisible))
        {
            foreach (var entry in _overlayAxesBySeries)
            {
                if (!IsRenderedSeriesVisible(entry.Key)) continue;
                entry.Value.Axis.IsVisible = true;
                break;
            }
        }

        foreach (var (plot, series) in _seriesByPlot)
        {
            if (series is null || !series.Source.Key.Equals(key))
            {
                continue;
            }

            plot.Axes.Left.IsVisible = isVisible;
            found = true;
            stackedPlotChanged = true;
            break;
        }

        if (found)
        {
            var viewport = GetCurrentViewport(
                Math.Max(1, (int)Math.Round(_plotControl.ActualWidth)));
            if (stackedPlotChanged)
            {
                ReflowStackedPlots(viewport);
            }

            if (_onlineRelativeTime) UpdateOnlineMarkerVisibility(viewport);
            else UpdateMarkerVisibility(viewport);
        }

        return found;
    }

    public bool TrySynchronizeMeasurementCursors(
        Plot sourcePlot,
        out double cursorASeconds,
        out double cursorBSeconds)
    {
        cursorASeconds = 0;
        cursorBSeconds = 0;
        if (!_measurementLines.TryGetValue(sourcePlot, out var sourceLines) ||
            !double.IsFinite(sourceLines.CursorA.X) ||
            !double.IsFinite(sourceLines.CursorB.X))
        {
            return false;
        }

        cursorASeconds = sourceLines.CursorA.X;
        cursorBSeconds = sourceLines.CursorB.X;
        foreach (var (_, lines) in _measurementLines)
        {
            lines.CursorA.X = cursorASeconds;
            lines.CursorB.X = cursorBSeconds;
        }

        return true;
    }

    public bool TryBeginMeasurementCursorDrag(Pixel pixel)
    {
        var plot = GetPlotAtPixel(pixel);
        if (plot is null ||
            !_measurementLines.TryGetValue(plot, out var lines))
        {
            return false;
        }

        var hitRect = plot.GetCoordinateRect(
            pixel,
            radius: 10,
            plot.Axes.Bottom,
            plot.Axes.Left);
        var line = new[] { lines.CursorB, lines.CursorA }
            .FirstOrDefault(item =>
                item.IsVisible &&
                item.IsDraggable &&
                item.IsUnderMouse(hitRect));
        if (line is null)
        {
            return false;
        }

        _measurementDragPlot = plot;
        _measurementLineBeingDragged = line;
        _plotControl.UserInputProcessor.Disable();
        return true;
    }

    public bool TryDragMeasurementCursor(
        Pixel pixel,
        out double cursorASeconds,
        out double cursorBSeconds)
    {
        cursorASeconds = 0;
        cursorBSeconds = 0;
        if (_measurementDragPlot is null ||
            _measurementLineBeingDragged is null)
        {
            return false;
        }

        _measurementLineBeingDragged.X =
            GetCoordinates(_measurementDragPlot, pixel).X;
        var synchronized = TrySynchronizeMeasurementCursors(
            _measurementDragPlot,
            out cursorASeconds,
            out cursorBSeconds);
        if (synchronized)
        {
            _plotControl.Refresh();
        }

        return synchronized;
    }

    public void EndMeasurementCursorDrag()
    {
        _measurementDragPlot = null;
        _measurementLineBeingDragged = null;
        _plotControl.UserInputProcessor.Enable();
    }

    public void HideMeasurementCursors()
    {
        foreach (var (_, lines) in _measurementLines)
        {
            lines.CursorA.IsVisible = false;
            lines.CursorB.IsVisible = false;
        }

        _plotControl.Refresh();
    }

    public void SavePng(string path, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var cursorVisibility = _crosshairs.ToDictionary(
            item => item.Key,
            item => item.Value.IsVisible);
        var measurementVisibility = _measurementLines.ToDictionary(
            item => item.Key,
            item => (item.Value.CursorA.IsVisible, item.Value.CursorB.IsVisible));
        try
        {
            foreach (var crosshair in _crosshairs.Values)
            {
                crosshair.IsVisible = false;
            }

            foreach (var (_, lines) in _measurementLines)
            {
                lines.CursorA.IsVisible = false;
                lines.CursorB.IsVisible = false;
            }

            _plotControl.Multiplot.SavePng(path, width, height);
        }
        finally
        {
            foreach (var (plot, isVisible) in cursorVisibility)
            {
                _crosshairs[plot].IsVisible = isVisible;
            }

            foreach (var (plot, visibility) in measurementVisibility)
            {
                _measurementLines[plot].CursorA.IsVisible = visibility.Item1;
                _measurementLines[plot].CursorB.IsVisible = visibility.Item2;
            }

            _plotControl.Refresh();
        }
    }

    private void RenderOverlay(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        var plot = new Plot();
        ConfigurePlot(plot, viewport);
        var yAxes = CreateOverlayAxes(plot, snapshot, preservedYRanges);
        foreach (var series in snapshot.Series)
        {
            var markerSeries = AddSeries(
                plot,
                series,
                yAxes[series.Source.Key],
                GetLineWidth(snapshot, series.Source.Key),
                IsSeriesVisible(snapshot, series.Source.Key));
            _markerSeriesByKey[series.Source.Key] = markerSeries;
        }

        plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
        AddCrosshair(plot);
        AddMeasurementLines(plot);
        _plotControl.Reset(plot);
        _seriesByPlot.Add(plot, null);
    }

    private void RenderLiveOverlayFromScratch(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        _seriesByPlot.Clear();
        _overlayAxesBySeries.Clear();
        _signalPlotsBySeries.Clear();
        _liveLoggersBySeries.Clear();
        _liveStateBySeries.Clear();
        _markerSeriesByKey.Clear();
        _crosshairs.Clear();
        _measurementLines.Clear();

        var plot = new Plot();
        ConfigurePlot(plot, viewport);
        var yAxes = CreateOverlayAxes(plot, snapshot, preservedYRanges);
        foreach (var series in snapshot.Series)
        {
            var logger = AddLiveSeries(
                plot,
                series,
                yAxes[series.Source.Key],
                GetLineWidth(snapshot, series.Source.Key),
                IsSeriesVisible(snapshot, series.Source.Key));
            _liveLoggersBySeries.Add(series.Source.Key, logger);
            _liveStateBySeries[series.Source.Key] = LiveSeriesState.From(series);
        }

        plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
        AddCrosshair(plot);
        AddMeasurementLines(plot);
        _plotControl.Reset(plot);
        _seriesByPlot.Add(plot, null);
    }

    private void UpdateLiveOverlay(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        foreach (var series in snapshot.Series)
        {
            if (!_liveLoggersBySeries.TryGetValue(series.Source.Key, out var logger) ||
                !_overlayAxesBySeries.TryGetValue(series.Source.Key, out var axisEntry))
            {
                RenderLiveOverlayFromScratch(snapshot, viewport, preservedYRanges);
                return;
            }

            if (!AppendLiveLogger(logger, series, series.Source.Key))
            {
                RenderLiveOverlayFromScratch(snapshot, viewport, preservedYRanges);
                return;
            }
            var range = ResolveYRange(series.Source.Key, snapshot, preservedYRanges);
            axisEntry.Axis.Range.Set(range.Min, range.Max);
            ApplyYAxisTickGenerator(axisEntry.Axis, series.Source.Key, snapshot, range);
        }

        foreach (var plot in Plots)
        {
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            ConfigureTimeAxis(plot, viewport);
        }
    }

    private bool CanUpdateLiveOverlay(ChartRenderSnapshot snapshot)
    {
        var snapshotKeys = snapshot.Series
            .Select(series => series.Source.Key)
            .ToHashSet();
        return _seriesByPlot.Count == 1 &&
            _seriesByPlot.Values.SingleOrDefault() is null &&
            _liveLoggersBySeries.Keys.ToHashSet().SetEquals(snapshotKeys);
    }

    private bool CanUpdateLiveStacked(ChartRenderSnapshot snapshot)
    {
        if (_seriesByPlot.Count != snapshot.Series.Count)
        {
            return false;
        }

        var currentKeys = _seriesByPlot.Values
            .Select(series => series?.Source.Key)
            .ToArray();
        if (currentKeys.Any(key => key is null))
        {
            return false;
        }

        return currentKeys
            .Cast<ChartSeriesKey>()
            .SequenceEqual(snapshot.Series.Select(series => series.Source.Key)) &&
            _liveLoggersBySeries.Keys
                .ToHashSet()
                .SetEquals(snapshot.Series.Select(series => series.Source.Key));
    }

    private void RenderStacked(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        var plots = snapshot.Series.Select((series, index) =>
        {
            var plot = new Plot();
            ConfigurePlot(plot, viewport);
            plot.Title(false);
            var isVisible = IsSeriesVisible(snapshot, series.Source.Key);
            plot.Axes.Left.IsVisible = isVisible;
            plot.Axes.Bottom.TickLabelStyle.IsVisible =
                index == snapshot.Series.Count - 1;
            plot.Axes.Bottom.Label.IsVisible = index == snapshot.Series.Count - 1;
            var markerSeries = AddSeries(
                plot,
                series,
                plot.Axes.Left,
                GetLineWidth(snapshot, series.Source.Key),
                isVisible);
            _markerSeriesByKey[series.Source.Key] = markerSeries;
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            var range = ResolveYRange(series.Source.Key, snapshot, preservedYRanges);
            plot.Axes.SetLimitsY(range.Min, range.Max);
            AddCrosshair(plot);
            AddMeasurementLines(plot);
            _seriesByPlot.Add(plot, series);
            return plot;
        }).ToArray();

        _plotControl.Reset(plots[0]);
        for (var index = 1; index < plots.Length; index++)
        {
            _plotControl.Multiplot.Subplots.Add(plots[index]);
        }

        ReflowStackedPlots(viewport);
    }

    private void RenderLiveStackedFromScratch(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        _seriesByPlot.Clear();
        _overlayAxesBySeries.Clear();
        _signalPlotsBySeries.Clear();
        _liveLoggersBySeries.Clear();
        _liveStateBySeries.Clear();
        _markerSeriesByKey.Clear();
        _crosshairs.Clear();
        _measurementLines.Clear();

        var plots = snapshot.Series.Select((series, index) =>
        {
            var plot = new Plot();
            ConfigurePlot(plot, viewport);
            plot.Title(false);
            var isVisible = IsSeriesVisible(snapshot, series.Source.Key);
            plot.Axes.Left.IsVisible = isVisible;
            plot.Axes.Bottom.TickLabelStyle.IsVisible =
                index == snapshot.Series.Count - 1;
            plot.Axes.Bottom.Label.IsVisible = index == snapshot.Series.Count - 1;
            var logger = AddLiveSeries(
                plot,
                series,
                plot.Axes.Left,
                GetLineWidth(snapshot, series.Source.Key),
                isVisible);
            _liveLoggersBySeries.Add(series.Source.Key, logger);
            _liveStateBySeries[series.Source.Key] = LiveSeriesState.From(series);
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            ApplyYRange(
                plot,
                ChartPlotKey.ForSeries(series.Source.Key),
                new[] { series },
                preservedYRanges);
            if (_onlineRelativeTime)
            {
                var range = ResolveYRange(series.Source.Key, snapshot, preservedYRanges);
                plot.Axes.SetLimitsY(range.Min, range.Max);
            }
            AddCrosshair(plot);
            AddMeasurementLines(plot);
            _seriesByPlot.Add(plot, series);
            return plot;
        }).ToArray();

        _plotControl.Reset(plots[0]);
        for (var index = 1; index < plots.Length; index++)
        {
            _plotControl.Multiplot.Subplots.Add(plots[index]);
        }

        ReflowStackedPlots(viewport);
    }

    private void UpdateLiveStacked(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        var plots = _seriesByPlot.Keys.ToArray();
        for (var index = 0; index < snapshot.Series.Count; index++)
        {
            var series = snapshot.Series[index];
            if (!_liveLoggersBySeries.TryGetValue(series.Source.Key, out var logger))
            {
                RenderLiveStackedFromScratch(snapshot, viewport, preservedYRanges);
                return;
            }

            var plot = plots[index];
            if (!AppendLiveLogger(logger, series, series.Source.Key))
            {
                RenderLiveStackedFromScratch(snapshot, viewport, preservedYRanges);
                return;
            }
            var isVisible = IsSeriesVisible(snapshot, series.Source.Key);
            logger.IsVisible = isVisible;
            plot.Axes.Left.IsVisible = isVisible;
            plot.Axes.Bottom.TickLabelStyle.IsVisible =
                index == snapshot.Series.Count - 1;
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            ConfigureTimeAxis(plot, viewport);
            plot.Axes.Bottom.Label.IsVisible = index == snapshot.Series.Count - 1;
            ApplyYRange(
                plot,
                ChartPlotKey.ForSeries(series.Source.Key),
                new[] { series },
                preservedYRanges);
        }

        ReflowStackedPlots(viewport);
    }

    private void ReflowStackedPlots(ChartWorkspaceViewport viewport)
    {
        var visiblePlots = _seriesByPlot
            .Where(entry => entry.Value is not null &&
                IsRenderedSeriesVisible(entry.Value.Source.Key))
            .Select(entry => entry.Key)
            .ToArray();
        var activePlots = visiblePlots.Length > 0
            ? visiblePlots
            : _seriesByPlot.Keys.Take(1).ToArray();
        if (activePlots.Length == 0)
        {
            return;
        }

        if (!Plots.SequenceEqual(activePlots))
        {
            _plotControl.Multiplot.Reset(activePlots[0]);
            for (var index = 1; index < activePlots.Length; index++)
            {
                _plotControl.Multiplot.Subplots.Add(activePlots[index]);
            }
        }

        foreach (var plot in _seriesByPlot.Keys)
        {
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            plot.Axes.Bottom.TickLabelStyle.IsVisible = false;
            plot.Axes.Bottom.Label.IsVisible = false;
        }

        activePlots[^1].Axes.Bottom.TickLabelStyle.IsVisible = true;
        activePlots[^1].Axes.Bottom.Label.IsVisible = true;
        _plotControl.Multiplot.Layout = new ScottPlot.MultiplotLayouts.Rows();
        _plotControl.Multiplot.SharedAxes.ShareX(activePlots);
        ApplyMeasuredStackedLayout(activePlots, viewport.PixelWidth);
    }

    private bool IsRenderedSeriesVisible(ChartSeriesKey key) =>
        _onlineSeries.TryGetValue(key, out var online)
            ? online.UserVisible
            : _signalPlotsBySeries.TryGetValue(key, out var signal) && signal.IsVisible ||
              _liveLoggersBySeries.TryGetValue(key, out var logger) && logger.IsVisible;

    private void ApplyMeasuredStackedLayout(
        IReadOnlyList<Plot> plots,
        int requestedWidth)
    {
        var width = Math.Max(400, requestedWidth);
        var height = Math.Max(
            320,
            (int)Math.Round(_plotControl.ActualHeight));

        foreach (var plot in plots)
        {
            plot.Layout.Default();
        }

        using var measurement = _plotControl.Multiplot.Render(width, height);
        var left = plots.Max(plot => plot.LastRender.DataRect.Left);
        var right = width - plots.Min(plot => plot.LastRender.DataRect.Right);
        left = Math.Clamp(left, 48, width / 3f);
        right = Math.Clamp(right, 12, width / 4f);

        for (var index = 0; index < plots.Count; index++)
        {
            var bottom = index == plots.Count - 1 ? 52 : 8;
            plots[index].Layout.Fixed(new PixelPadding(
                left,
                right,
                bottom,
                top: 6));
        }
    }

    private void ConfigurePlot(
        Plot plot,
        ChartWorkspaceViewport? viewport = null)
    {
        plot.HideLegend();
        plot.FigureBackground.Color = Color.FromHex("#FFFFFF");
        plot.DataBackground.Color = Color.FromHex("#FFFFFF");
        plot.Grid.MajorLineColor = Color.FromHex("#E2E8F0");
        plot.Grid.MinorLineColor = Color.FromHex("#F1F5F9");
        if (viewport is not null)
        {
            ConfigureTimeAxis(plot, viewport);
        }
        else
        {
            plot.Axes.Bottom.TickGenerator = new NumericAutomatic
            {
                LabelFormatter = ChartTimeFormatter.FormatTimestamp
            };
            plot.Axes.Bottom.Label.Text = string.Empty;
        }
    }

    private void ConfigureTimeAxis(
        Plot plot,
        ChartWorkspaceViewport viewport)
    {
        if (_onlineRelativeTime)
        {
            if (_onlineCalendarTime)
            {
                var anchor = _onlineTimeAnchor;
                if (anchor is null)
                {
                    plot.Axes.Bottom.TickGenerator = new NumericAutomatic { LabelFormatter = _ => "--" };
                    plot.Axes.Bottom.Label.Text = string.Empty;
                    return;
                }
                var start = anchor.ToUnixSeconds(viewport.StartSeconds);
                var end = anchor.ToUnixSeconds(viewport.EndSeconds);
                var anchorCrossesDate = ChartTimeFormatter.CrossesLocalDate(start, end);
                plot.Axes.Bottom.TickGenerator = new NumericAutomatic
                {
                    LabelFormatter = seconds => ChartTimeFormatter.FormatAxisTick(
                        anchor.ToUnixSeconds(seconds), anchorCrossesDate)
                };
                plot.Axes.Bottom.Label.Text = ChartTimeFormatter.GetAxisDateTitle(start, end) ?? string.Empty;
                return;
            }
            plot.Axes.Bottom.TickGenerator = new NumericAutomatic
            {
                LabelFormatter = value => value.ToString("0.################", System.Globalization.CultureInfo.InvariantCulture)
            };
            plot.Axes.Bottom.Label.Text = "s";
            return;
        }
        var crossesDate = ChartTimeFormatter.CrossesLocalDate(
            viewport.StartSeconds,
            viewport.EndSeconds);
        plot.Axes.Bottom.TickGenerator = new NumericAutomatic
        {
            LabelFormatter = value => ChartTimeFormatter.FormatAxisTick(value, crossesDate)
        };
        plot.Axes.Bottom.Label.Text = ChartTimeFormatter.GetAxisDateTitle(
            viewport.StartSeconds,
            viewport.EndSeconds) ?? string.Empty;
    }

    private Dictionary<ChartSeriesKey, IYAxis> CreateOverlayAxes(
        Plot plot,
        ChartRenderSnapshot snapshot,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        var axes = new Dictionary<ChartSeriesKey, IYAxis>();
        plot.Axes.Left.IsVisible = false;
        plot.Axes.Right.IsVisible = false;

        var seriesKeys = snapshot.Series
            .Select(series => series.Source.Key)
            .ToHashSet();
        var visibleAxisKeyList = snapshot.VisibleYAxisKeys
            .Take(ChartWorkspaceController.MaxVisibleYAxes)
            .Where(seriesKeys.Contains)
            .ToList();
        visibleAxisKeyList.RemoveAll(key => !IsSeriesVisible(snapshot, key));
        if (visibleAxisKeyList.Count == 0)
        {
            var firstVisible = snapshot.Series.FirstOrDefault(series => IsSeriesVisible(snapshot, series.Source.Key));
            if (firstVisible is not null) visibleAxisKeyList.Add(firstVisible.Source.Key);
        }

        var visibleAxisKeys = visibleAxisKeyList.ToHashSet();
        var visibleAxisIndex = 0;

        foreach (var series in snapshot.Series)
        {
            var key = series.Source.Key;
            var isVisibleAxis = visibleAxisKeys.Contains(key);
            var axis = isVisibleAxis && visibleAxisIndex++ == 0
                ? plot.Axes.Left
                : plot.Axes.AddLeftAxis();

            axis.IsVisible = isVisibleAxis;
            axis.TickGenerator = new NumericAutomatic();
            var range = ResolveYRange(key, snapshot, preservedYRanges);
            axis.Range.Set(range.Min, range.Max);
            ApplyYAxisTickGenerator(axis, key, snapshot, range);
            var color = ParseColor(series.Source.Series.Signal.Color);
            TrySetAxisLabel(axis, FormatSignalLabel(series.Source.Series.Signal));
            plot.Axes.Color(axis, color);

            axes.Add(key, axis);
            _overlayAxesBySeries.Add(key, (plot, axis));
        }

        return axes;
    }

    private static CoordinateRange ResolveYRange(
        ChartSeriesKey key,
        ChartRenderSnapshot snapshot,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        if (preservedYRanges is not null &&
            preservedYRanges.TryGetValue(ChartPlotKey.ForSeries(key), out var preserved) &&
            preserved.Span > 0)
        {
            return preserved;
        }

        var range = snapshot.YAxisRanges.GetValueOrDefault(key) ??
            ChartYAxisRange.Auto(-1, 1);
        return ResolveAlignedYRange(
            key,
            snapshot,
            new CoordinateRange(range.Minimum, range.Maximum));
    }

    private static CoordinateRange ResolveAlignedYRange(
        ChartSeriesKey key,
        ChartRenderSnapshot snapshot,
        CoordinateRange baseRange)
    {
        if (!snapshot.YAxisTickAlignments.TryGetValue(key, out var alignment) ||
            !alignment.IsParticipant)
        {
            return baseRange;
        }

        var baseSpan = baseRange.Span > 0 && double.IsFinite(baseRange.Span)
            ? baseRange.Span
            : alignment.Step * MinimumTickCountAroundAnchor;
        var span = Math.Max(baseSpan, alignment.Step * MinimumTickCountAroundAnchor);
        var minimum = alignment.Value - span * AlignmentAnchorFractionFromBottom;
        return new CoordinateRange(minimum, minimum + span);
    }

    private static void ApplyYAxisTickGenerator(
        IYAxis axis,
        ChartSeriesKey key,
        ChartRenderSnapshot snapshot,
        CoordinateRange range)
    {
        if (!snapshot.YAxisTickAlignments.TryGetValue(key, out var alignment) ||
            !alignment.IsParticipant)
        {
            axis.TickGenerator = new NumericAutomatic();
            return;
        }

        var ticks = GenerateAlignedTicks(range, alignment.Value, alignment.Step);
        if (ticks.Length == 0)
        {
            axis.TickGenerator = new NumericAutomatic();
            return;
        }

        var labels = ticks.Select(FormatYAxisTickLabel).ToArray();
        if (labels.Distinct().Count() != ticks.Length)
            labels = ticks.Select(value => value.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        axis.SetTicks(ticks, labels);
        using var paint = Paint.NewDisposablePaint();
        axis.RegenerateTicks(new PixelLength(300), paint);
    }

    private static double[] GenerateAlignedTicks(
        CoordinateRange range,
        double alignmentValue,
        double step)
    {
        if (!double.IsFinite(range.Min) ||
            !double.IsFinite(range.Max) ||
            !double.IsFinite(alignmentValue) ||
            !double.IsFinite(step) ||
            step <= 0)
        {
            return Array.Empty<double>();
        }

        var requestedTicks = GenerateAlignedTicksAtStep(
            range,
            alignmentValue,
            step);
        if (requestedTicks.Length >= MinimumReadableAlignedTickCount)
        {
            return requestedTicks;
        }

        var supplementalStep = Math.Abs(range.Span) / MinimumTickCountAroundAnchor;
        if (!double.IsFinite(supplementalStep) || supplementalStep <= 0d)
        {
            return requestedTicks;
        }

        var subdivisions = Math.Ceiling(step / supplementalStep);
        var effectiveStep = double.IsFinite(subdivisions)
            ? step / Math.Max(1d, subdivisions)
            : supplementalStep;
        return GenerateAlignedTicksAtStep(range, alignmentValue, effectiveStep);
    }

    private static double[] GenerateAlignedTicksAtStep(
        CoordinateRange range,
        double alignmentValue,
        double step)
    {
        if (!double.IsFinite(step) || step <= 0d)
        {
            return Array.Empty<double>();
        }

        var min = Math.Min(range.Min, range.Max);
        var max = Math.Max(range.Min, range.Max);
        var span = max - min;
        if (!double.IsFinite(span) || span < 0)
            return Array.Empty<double>();
        var minimumStep = span / (MaximumAlignedTickCount - 1d);
        if (step < minimumStep)
        {
            var multiplier = Math.Ceiling(minimumStep / step);
            step = double.IsFinite(multiplier) ? step * multiplier : minimumStep;
        }
        if (!double.IsFinite(step) || step <= 0)
            return Array.Empty<double>();
        var firstIndex = Math.Ceiling((min - alignmentValue) / step);
        var lastIndex = Math.Floor((max - alignmentValue) / step);
        if (!double.IsFinite(firstIndex) || !double.IsFinite(lastIndex))
            return Array.Empty<double>();
        if (lastIndex < firstIndex)
        {
            return alignmentValue >= min && alignmentValue <= max
                ? new[] { alignmentValue }
                : Array.Empty<double>();
        }

        var count = (int)Math.Min(MaximumAlignedTickCount, lastIndex - firstIndex + 1d);
        var ticks = new List<double>(count);

        for (var offset = 0; offset < count; offset++)
        {
            var index = firstIndex + offset;
            var value = alignmentValue + index * step;
            if (!double.IsFinite(value) || value < min || value > max ||
                (ticks.Count > 0 && value <= ticks[^1]))
            {
                continue;
            }

            ticks.Add(value == 0d ? 0d : value);
        }

        if (ticks.Count < MaximumAlignedTickCount && alignmentValue >= min &&
            alignmentValue <= max &&
            !ticks.Any(value => Math.Abs(value - alignmentValue) <= step * 1e-9))
        {
            ticks.Add(alignmentValue);
            ticks.Sort();
        }

        return ticks.ToArray();
    }

    private static string FormatYAxisTickLabel(double value) =>
        value.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);

    private MarkerSeries AddSeries(
        Plot plot,
        ChartDisplaySeries series,
        IYAxis yAxis,
        double lineWidth,
        bool isVisible)
    {
        var color = ParseColor(series.Source.Series.Signal.Color);
        var line = plot.Add.SignalXY(
            series.LineTimesArray,
            series.LineValuesArray);
        line.Axes.YAxis = yAxis;
        line.LineWidth = (float)lineWidth;
        line.MarkerSize = 0;
        line.Color = color;
        line.ConnectStyle = ConnectStyle.StepHorizontal;
        line.LegendText = FormatSignalLabel(series.Source.Series.Signal);
        line.IsVisible = isVisible;
        _signalPlotsBySeries[series.Source.Key] = line;

        var marker = plot.Add.ScatterPoints(
            series.RealTimesArray,
            series.RealValuesArray,
            color);
        marker.Axes.YAxis = yAxis;
        marker.MarkerSize = Math.Max(
            MarkerLineClearancePixels,
            (float)lineWidth + MarkerLineClearancePixels);
        marker.LineWidth = 0;
        marker.IsVisible = false;

        return new MarkerSeries(
            marker,
            series.RealTimesArray,
            isVisible);
    }

    private DataLogger AddLiveSeries(
        Plot plot,
        ChartDisplaySeries series,
        IYAxis yAxis,
        double lineWidth,
        bool isVisible)
    {
        var color = ParseColor(series.Source.Series.Signal.Color);
        var logger = plot.Add.DataLogger();
        if (_onlineRelativeTime)
        {
            logger.ManageAxisLimits = false;
            // Dense live stairs otherwise spend seconds tessellating an antialiased Skia path.
            logger.LineStyle.AntiAlias = false;
        }
        logger.Color = color;
        logger.LineWidth = (float)lineWidth;
        logger.MarkerSize = 0;
        logger.ConnectStyle = ConnectStyle.StepHorizontal;
        logger.Axes.YAxis = yAxis;
        logger.IsVisible = isVisible;
        FillLiveLogger(logger, series);
        return logger;
    }

    private static double GetLineWidth(
        ChartRenderSnapshot snapshot,
        ChartSeriesKey key) =>
        snapshot.LineWidths.TryGetValue(key, out var lineWidth)
            ? lineWidth
            : 1.5d;

    private static bool IsSeriesVisible(
        ChartRenderSnapshot snapshot,
        ChartSeriesKey key) =>
        !snapshot.SeriesVisibility.TryGetValue(key, out var isVisible) ||
        isVisible;

    private static void FillLiveLogger(
        DataLogger logger,
        ChartDisplaySeries series)
    {
        logger.Data.Clear();
        for (var index = 0; index < series.LineTimesArray.Length; index++)
        {
            logger.Add(
                series.LineTimesArray[index],
                series.LineValuesArray[index]);
        }
    }

    private bool AppendLiveLogger(
        DataLogger logger,
        ChartDisplaySeries series,
        ChartSeriesKey key)
    {
        var nextState = LiveSeriesState.From(series);
        if (!_liveStateBySeries.TryGetValue(key, out var previousState))
        {
            FillLiveLogger(logger, series);
            _liveStateBySeries[key] = nextState;
            return true;
        }

        if (nextState.Count < previousState.Count ||
            !SameTimestamp(nextState.FirstTimestamp, previousState.FirstTimestamp) ||
            (nextState.Count > previousState.Count &&
             series.LineTimesArray[previousState.Count] <= previousState.LastTimestamp))
        {
            FillLiveLogger(logger, series);
            _liveStateBySeries[key] = nextState;
            return true;
        }

        for (var index = previousState.Count; index < series.LineTimesArray.Length; index++)
        {
            logger.Add(
                series.LineTimesArray[index],
                series.LineValuesArray[index]);
        }

        _liveStateBySeries[key] = nextState;
        return true;
    }

    private static bool SameTimestamp(double left, double right) =>
        double.IsNaN(left) && double.IsNaN(right) ||
        left.Equals(right);

    private void AddCrosshair(Plot plot)
    {
        var crosshair = plot.Add.Crosshair(0, 0);
        crosshair.IsVisible = false;
        crosshair.EnableAutoscale = false;
        crosshair.LineColor = Color.FromHex("#475569");
        crosshair.LineWidth = 1;
        crosshair.LinePattern = LinePattern.Dashed;
        crosshair.MarkerSize = 5;
        _crosshairs.Add(plot, crosshair);
    }

    private void AddMeasurementLines(Plot plot)
    {
        var cursorA = plot.Add.VerticalLine(0);
        cursorA.IsVisible = false;
        cursorA.IsDraggable = true;
        cursorA.EnableAutoscale = false;
        cursorA.Text = "A";
        cursorA.LineColor = Color.FromHex("#2563EB");
        cursorA.LineWidth = 1.5f;
        cursorA.LinePattern = LinePattern.Dashed;

        var cursorB = plot.Add.VerticalLine(0);
        cursorB.IsVisible = false;
        cursorB.IsDraggable = true;
        cursorB.EnableAutoscale = false;
        cursorB.Text = "B";
        cursorB.LineColor = Color.FromHex("#DC2626");
        cursorB.LineWidth = 1.5f;
        cursorB.LinePattern = LinePattern.Dashed;

        _measurementLines.Add(plot, (cursorA, cursorB));
    }

    private static void ApplyYRange(
        Plot plot,
        ChartPlotKey key,
        IEnumerable<ChartDisplaySeries> series,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        if (preservedYRanges is not null &&
            preservedYRanges.TryGetValue(key, out var range) &&
            range.Span > 0)
        {
            plot.Axes.SetLimitsY(range.Min, range.Max);
            return;
        }

        var hasFiniteValue = false;
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        foreach (var item in series)
        {
            foreach (var value in item.RealValues)
            {
                if (!double.IsFinite(value))
                {
                    continue;
                }

                hasFiniteValue = true;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }
        }

        if (!hasFiniteValue)
        {
            plot.Axes.SetLimitsY(-1, 1);
            return;
        }

        var padding = maximum > minimum
            ? (maximum - minimum) * 0.05
            : Math.Max(1, Math.Abs(minimum) * 0.05);
        plot.Axes.SetLimitsY(minimum - padding, maximum + padding);
    }

    private static Color ParseColor(string color)
    {
        try
        {
            return Color.FromHex(color);
        }
        catch (FormatException)
        {
            return Colors.Blue;
        }
    }

    private static string FormatSignalLabel(
        SelectedSignal signal,
        bool includeMessageName = false)
    {
        var name = includeMessageName
            ? $"{signal.MessageName}.{signal.SignalName}"
            : signal.SignalName;
        return string.IsNullOrWhiteSpace(signal.Unit)
            ? name
            : $"{name} ({signal.Unit})";
    }

    private static void TrySetAxisLabel(object axis, string labelText)
    {
        var label = axis.GetType().GetProperty("Label")?.GetValue(axis);
        var textProperty = label?.GetType().GetProperty("Text");
        if (textProperty is { CanWrite: true } &&
            textProperty.PropertyType == typeof(string))
        {
            textProperty.SetValue(label, labelText);
        }
    }

    private static void TrySetAxisColor(object axis, Color color)
    {
        foreach (var propertyName in new[]
        {
            "MajorTickStyle",
            "MinorTickStyle",
            "TickLabelStyle",
            "FrameLineStyle",
            "Label"
        })
        {
            var style = axis.GetType().GetProperty(propertyName)?.GetValue(axis);
            TrySetColorProperty(style, color);
        }
    }

    private static void TrySetColorProperty(object? target, Color color)
    {
        if (target is null)
        {
            return;
        }

        foreach (var propertyName in new[] { "Color", "ForeColor", "FontColor", "LineColor" })
        {
            var property = target.GetType().GetProperty(propertyName);
            if (property is { CanWrite: true } &&
                property.PropertyType == typeof(Color))
            {
                property.SetValue(target, color);
            }
        }
    }

    private static int LowerBound(double[] values, double target)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (values[middle] < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static int UpperBound(double[] values, double target)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (values[middle] <= target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private sealed class MarkerSeries
    {
        public MarkerSeries(
            Scatter marker,
            double[] realTimes,
            bool seriesIsVisible)
        {
            Marker = marker;
            RealTimes = realTimes;
            SeriesIsVisible = seriesIsVisible;
        }

        public Scatter Marker { get; }

        public double[] RealTimes { get; }

        public bool SeriesIsVisible { get; set; }
    }

    private readonly record struct LiveSeriesState(
        int Count,
        double FirstTimestamp,
        double LastTimestamp)
    {
        public static LiveSeriesState From(ChartDisplaySeries series) =>
            series.LineTimesArray.Length == 0
                ? new LiveSeriesState(0, double.NaN, double.NaN)
                : new LiveSeriesState(
                    series.LineTimesArray.Length,
                    series.LineTimesArray[0],
                    series.LineTimesArray[^1]);
    }
}
