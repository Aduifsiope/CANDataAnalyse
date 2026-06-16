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
    private readonly Dictionary<Plot, Crosshair> _crosshairs = new();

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
        _crosshairs.Clear();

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

    public void SavePng(string path, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var cursorVisibility = _crosshairs.ToDictionary(
            item => item.Key,
            item => item.Value.IsVisible);
        try
        {
            foreach (var crosshair in _crosshairs.Values)
            {
                crosshair.IsVisible = false;
            }

            _plotControl.Multiplot.SavePng(path, width, height);
        }
        finally
        {
            foreach (var (plot, isVisible) in cursorVisibility)
            {
                _crosshairs[plot].IsVisible = isVisible;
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
        foreach (var series in snapshot.Series)
        {
            AddSeries(plot, series);
        }

        plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
        ApplyYRange(
            plot,
            ChartPlotKey.Overlay,
            snapshot.Series,
            preservedYRanges);
        AddCrosshair(plot);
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
            AddSeries(plot, series);
            plot.Axes.SetLimitsX(viewport.StartSeconds, viewport.EndSeconds);
            ApplyYRange(
                plot,
                ChartPlotKey.ForSeries(series.Source.Key),
                new[] { series },
                preservedYRanges);
            AddCrosshair(plot);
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

    private static void AddSeries(Plot plot, ChartDisplaySeries series)
    {
        var color = ParseColor(series.Source.Series.Signal.Color);
        var line = plot.Add.ScatterLine(
            series.LineTimesArray,
            series.LineValuesArray,
            color);
        line.LineWidth = 1.5f;
        line.MarkerSize = 0;
        line.LegendText = FormatSignalLabel(series.Source.Series.Signal);

        if (series.ShowMarkers)
        {
            var points = plot.Add.ScatterPoints(
                series.RealTimesArray,
                series.RealValuesArray,
                color);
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
}
