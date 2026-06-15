using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Charting;

public sealed record ChartSeriesSource
{
    public ChartSeriesSource(
        SignalTimeSeries series,
        IEnumerable<CanValueDescription>? valueDescriptions = null)
    {
        ArgumentNullException.ThrowIfNull(series);

        Series = series;
        ValueDescriptions = Array.AsReadOnly(
            (valueDescriptions ?? Array.Empty<CanValueDescription>()).ToArray());
        ValidationDiagnostic = ChartSeriesValidator.Validate(series);
        Statistics = ChartSeriesStatistics.Calculate(series.Values);
    }

    public SignalTimeSeries Series { get; }

    public ChartSeriesKey Key => ChartSeriesKey.From(Series.Signal);

    public IReadOnlyList<CanValueDescription> ValueDescriptions { get; }

    public ChartSeriesDiagnostic? ValidationDiagnostic { get; }

    public ChartSeriesStatistics Statistics { get; }
}
