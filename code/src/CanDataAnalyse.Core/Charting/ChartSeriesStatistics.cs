namespace CanDataAnalyse.Core.Charting;

public sealed record ChartSeriesStatistics(
    int Count,
    double? Minimum,
    double? Maximum,
    double? Average)
{
    public static ChartSeriesStatistics Calculate(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return new ChartSeriesStatistics(0, null, null, null);
        }

        var minimum = values[0];
        var maximum = values[0];
        var sum = 0d;
        foreach (var value in values)
        {
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
            sum += value;
        }

        return new ChartSeriesStatistics(
            values.Count,
            minimum,
            maximum,
            sum / values.Count);
    }
}
