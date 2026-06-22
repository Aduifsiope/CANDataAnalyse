using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartDualCursorSeriesMeasurement(
    ChartSeriesKey Key,
    ChartCursorSample? CursorA,
    ChartCursorSample? CursorB)
{
    public bool HasBothSamples => CursorA is not null && CursorB is not null;

    public double? DeltaValue => HasBothSamples
        ? CursorB!.Value - CursorA!.Value
        : null;
}
