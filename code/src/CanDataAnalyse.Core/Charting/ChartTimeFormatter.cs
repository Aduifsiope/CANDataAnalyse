using System.Globalization;

namespace CanDataAnalyse.Core.Charting;

public static class ChartTimeFormatter
{
    public static string Format(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(seconds),
                "Chart time must be finite.");
        }

        var sign = seconds < 0 ? "-" : string.Empty;
        var totalMilliseconds = checked((long)Math.Round(
            Math.Abs(seconds) * 1000,
            MidpointRounding.AwayFromZero));
        var days = totalMilliseconds / 86_400_000;
        var remainder = totalMilliseconds % 86_400_000;
        var hours = remainder / 3_600_000;
        remainder %= 3_600_000;
        var minutes = remainder / 60_000;
        remainder %= 60_000;
        var wholeSeconds = remainder / 1000;
        var milliseconds = remainder % 1000;
        var time = string.Create(
            CultureInfo.InvariantCulture,
            $"{hours:00}:{minutes:00}:{wholeSeconds:00}.{milliseconds:000}");

        return days > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{sign}{days}d {time}")
            : sign + time;
    }
}
