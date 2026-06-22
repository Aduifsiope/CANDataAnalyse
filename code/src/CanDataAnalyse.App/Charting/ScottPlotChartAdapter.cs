using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.TickGenerators;
using ScottPlot.WPF;

namespace CanDataAnalyse.App.Charting;

public sealed class ScottPlotChartAdapter
{
    private readonly WpfPlot _plotControl;
    private readonly Dictionary<Plot, ChartDisplaySeries?> _seriesByPlot = new();
    private readonly Dictionary<ChartSeriesKey, (Plot Plot, IYAxis Axis)> _overlayAxesBySeries = new();
    private readonly Dictionary<Plot, Crosshair> _crosshairs = new();
    private readonly Dictionary<Plot, (VerticalLine CursorA, VerticalLine CursorB)> _measurementLines = new();

    public ScottPlotChartAdapter(WpfPlot plotControl)
    {
        ArgumentNullException.ThrowIfNull(plotControl);
        _plotControl = plotControl;
    }

    public IReadOnlyList<Plot> Plots => _seriesByPlot.Keys.ToArray();

    public void Render(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(viewport);

        _seriesByPlot.Clear();
        _overlayAxesBySeries.Clear();
        _crosshairs.Clear();
        _measurementLines.Clear();

        if (snapshot.Series.Count == 0)
        {
            var emptyPlot = new Plot();
            emptyPlot.Title("没有可显示的曲线");
            ConfigurePlot(emptyPlot);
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
        ConfigurePlot(plot);
        var yAxes = CreateOverlayAxes(plot, snapshot, preservedYRanges);
        foreach (var series in snapshot.Series)
        {
            AddSeries(
                plot,
                series,
                yAxes[series.Source.Key]);
        }

        plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
        AddCrosshair(plot);
        AddMeasurementLines(plot);
        _plotControl.Reset(plot);
        _seriesByPlot.Add(plot, null);
    }

    private void RenderStacked(
        ChartRenderSnapshot snapshot,
        ChartWorkspaceViewport viewport,
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        var plots = snapshot.Series.Select((series, index) =>
        {
            var plot = new Plot();
            ConfigurePlot(plot);
            plot.Title(false);
            plot.Axes.Bottom.TickLabelStyle.IsVisible =
                index == snapshot.Series.Count - 1;
            AddSeries(plot, series, plot.Axes.Left);
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            ApplyYRange(
                plot,
                ChartPlotKey.ForSeries(series.Source.Key),
                new[] { series },
                preservedYRanges);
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

        _plotControl.Multiplot.Layout = new ScottPlot.MultiplotLayouts.Rows();
        _plotControl.Multiplot.SharedAxes.ShareX(plots);
        ApplyMeasuredStackedLayout(plots, viewport.PixelWidth);
    }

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
            var bottom = index == plots.Count - 1 ? 34 : 8;
            plots[index].Layout.Fixed(new PixelPadding(
                left,
                right,
                bottom,
                top: 6));
        }
    }

    private static void ConfigurePlot(Plot plot)
    {
        plot.HideLegend();
        plot.FigureBackground.Color = Color.FromHex("#FFFFFF");
        plot.DataBackground.Color = Color.FromHex("#FFFFFF");
        plot.Grid.MajorLineColor = Color.FromHex("#E2E8F0");
        plot.Grid.MinorLineColor = Color.FromHex("#F1F5F9");
        plot.Axes.Bottom.TickGenerator = new NumericAutomatic
        {
            LabelFormatter = ChartTimeFormatter.Format
        };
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
        if (visibleAxisKeyList.Count == 0 && snapshot.Series.Count > 0)
        {
            visibleAxisKeyList.Add(snapshot.Series[0].Source.Key);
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
            if (isVisibleAxis)
            {
                var color = ParseColor(series.Source.Series.Signal.Color);
                TrySetAxisLabel(axis, FormatSignalLabel(series.Source.Series.Signal));
                plot.Axes.Color(axis, color);
            }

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
        return new CoordinateRange(range.Minimum, range.Maximum);
    }

    private static void AddSeries(
        Plot plot,
        ChartDisplaySeries series,
        IYAxis yAxis)
    {
        var color = ParseColor(series.Source.Series.Signal.Color);
        var line = plot.Add.ScatterLine(
            series.LineTimesArray,
            series.LineValuesArray,
            color);
        line.Axes.YAxis = yAxis;
        line.LineWidth = 1.5f;
        line.MarkerSize = 0;
        line.LegendText = FormatSignalLabel(series.Source.Series.Signal);

        if (series.ShowMarkers)
        {
            var points = plot.Add.ScatterPoints(
                series.RealTimesArray,
                series.RealValuesArray,
                color);
            points.Axes.YAxis = yAxis;
            points.MarkerSize = 4;
            points.LineWidth = 0;
        }
    }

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
        cursorA.LineColor = Color.FromHex("#0F172A");
        cursorA.LineWidth = 1.5f;
        cursorA.LinePattern = LinePattern.Solid;

        var cursorB = plot.Add.VerticalLine(0);
        cursorB.IsVisible = false;
        cursorB.LineColor = Color.FromHex("#0F172A");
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
}
