using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Charting;

internal static class ChartSeriesValidator
{
    public static ChartSeriesDiagnostic? Validate(SignalTimeSeries series)
    {
        if (series.Timestamps.Count == 0)
        {
            return new ChartSeriesDiagnostic(
                series.Signal,
                ChartSeriesDiagnosticCode.EmptySeries,
                null,
                "Signal contains no samples.");
        }

        for (var index = 0; index < series.Timestamps.Count; index++)
        {
            if (!double.IsFinite(series.Timestamps[index]))
            {
                return new ChartSeriesDiagnostic(
                    series.Signal,
                    ChartSeriesDiagnosticCode.NonFiniteTimestamp,
                    index,
                    "Signal contains a non-finite timestamp.");
            }

            if (!double.IsFinite(series.Values[index]))
            {
                return new ChartSeriesDiagnostic(
                    series.Signal,
                    ChartSeriesDiagnosticCode.NonFiniteValue,
                    index,
                    "Signal contains a non-finite value.");
            }

            if (index > 0 && series.Timestamps[index] < series.Timestamps[index - 1])
            {
                return new ChartSeriesDiagnostic(
                    series.Signal,
                    ChartSeriesDiagnosticCode.TimeOutOfOrder,
                    index,
                    "Signal timestamps are out of order.");
            }
        }

        return null;
    }
}
