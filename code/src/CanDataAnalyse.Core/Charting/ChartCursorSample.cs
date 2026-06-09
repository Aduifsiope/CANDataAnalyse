namespace CanDataAnalyse.Core.Charting;

public sealed record ChartCursorSample(
    ChartSeriesSource Source,
    double TimestampSeconds,
    double Value,
    string TimeText,
    string ValueText,
    string? EnumText);
