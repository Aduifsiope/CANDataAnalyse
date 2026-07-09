using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartLegendItem(
    ChartSeriesKey Key,
    string DisplayName,
    string SignalName,
    string Unit,
    string Color,
    bool IsVisible,
    string StatisticsText,
    ChartYAxisTickAlignment? YAxisTickAlignment = null);
