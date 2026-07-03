using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartYAxisRange
{
    private ChartYAxisRange(
        ChartYAxisRangeMode mode,
        double minimum,
        double maximum)
    {
        Mode = mode;
        Minimum = minimum;
        Maximum = maximum;
    }

    public ChartYAxisRangeMode Mode { get; }

    public double Minimum { get; }

    public double Maximum { get; }

    public static ChartYAxisRange Auto(double minimum, double maximum) =>
        Create(ChartYAxisRangeMode.Auto, minimum, maximum);

    public static ChartYAxisRange Manual(double minimum, double maximum) =>
        Create(ChartYAxisRangeMode.Manual, minimum, maximum);

    private static ChartYAxisRange Create(
        ChartYAxisRangeMode mode,
        double minimum,
        double maximum)
    {
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum))
        {
            throw new ArgumentException(T(
                "Chart.YAxisFinite",
                "Y 轴范围必须是有限数值。"));
        }

        if (minimum >= maximum)
        {
            throw new ArgumentException(T(
                "Chart.YAxisOrder",
                "Y 轴最小值必须小于最大值。"));
        }

        return new ChartYAxisRange(mode, minimum, maximum);
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);
}
