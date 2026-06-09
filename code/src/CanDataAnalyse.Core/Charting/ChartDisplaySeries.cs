namespace CanDataAnalyse.Core.Charting;

public sealed record ChartDisplaySeries
{
    public ChartDisplaySeries(
        ChartSeriesSource source,
        IEnumerable<double> lineTimes,
        IEnumerable<double> lineValues,
        IEnumerable<double> realTimes,
        IEnumerable<double> realValues,
        bool showMarkers)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(lineTimes);
        ArgumentNullException.ThrowIfNull(lineValues);
        ArgumentNullException.ThrowIfNull(realTimes);
        ArgumentNullException.ThrowIfNull(realValues);

        Source = source;
        LineTimes = Array.AsReadOnly(lineTimes.ToArray());
        LineValues = Array.AsReadOnly(lineValues.ToArray());
        RealTimes = Array.AsReadOnly(realTimes.ToArray());
        RealValues = Array.AsReadOnly(realValues.ToArray());
        ShowMarkers = showMarkers;

        if (LineTimes.Count != LineValues.Count)
        {
            throw new ArgumentException("Line coordinates must have equal lengths.");
        }

        if (RealTimes.Count != RealValues.Count)
        {
            throw new ArgumentException("Real-point coordinates must have equal lengths.");
        }
    }

    public ChartSeriesSource Source { get; }

    public IReadOnlyList<double> LineTimes { get; }

    public IReadOnlyList<double> LineValues { get; }

    public IReadOnlyList<double> RealTimes { get; }

    public IReadOnlyList<double> RealValues { get; }

    public bool ShowMarkers { get; }
}
