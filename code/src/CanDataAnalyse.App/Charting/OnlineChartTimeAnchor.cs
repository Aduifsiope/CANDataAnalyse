using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record OnlineChartTimeAnchor(DateTimeOffset LocalStartTime, double DeviceStartSeconds)
{
    public double ToUnixSeconds(double deviceSeconds) =>
        (LocalStartTime - DateTimeOffset.UnixEpoch).TotalSeconds + deviceSeconds - DeviceStartSeconds;

    public string FormatTimestamp(double deviceSeconds) =>
        ChartTimeFormatter.FormatTimestamp(ToUnixSeconds(deviceSeconds));
}
