using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Charting;

public readonly record struct ChartSeriesKey(
    uint MessageId,
    CanFrameFormat MessageFormat,
    string SignalName)
{
    public static ChartSeriesKey From(SelectedSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new ChartSeriesKey(
            signal.MessageId,
            signal.MessageFormat,
            signal.SignalName);
    }
}
