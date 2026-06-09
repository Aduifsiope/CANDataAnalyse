using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public readonly record struct ChartPlotKey(
    bool IsOverlay,
    ChartSeriesKey SeriesKey)
{
    public static ChartPlotKey Overlay { get; } = new(true, default);

    public static ChartPlotKey ForSeries(ChartSeriesKey key) => new(false, key);
}
