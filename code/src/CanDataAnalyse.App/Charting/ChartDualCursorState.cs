using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartDualCursorState
{
    public ChartDualCursorState(
        double? cursorASeconds,
        double? cursorBSeconds,
        IEnumerable<ChartDualCursorSeriesMeasurement> series)
    {
        Series = Array.AsReadOnly(series.ToArray());
        CursorASeconds = cursorASeconds;
        CursorBSeconds = cursorBSeconds;
    }

    public double? CursorASeconds { get; }

    public double? CursorBSeconds { get; }

    public bool HasBothCursors => CursorASeconds.HasValue && CursorBSeconds.HasValue;

    public double? DeltaTimeSeconds => HasBothCursors
        ? Math.Abs(CursorBSeconds!.Value - CursorASeconds!.Value)
        : null;

    public string DeltaTimeText => DeltaTimeSeconds.HasValue
        ? ChartTimeFormatter.Format(DeltaTimeSeconds.Value)
        : "--";

    public IReadOnlyList<ChartDualCursorSeriesMeasurement> Series { get; }
}
