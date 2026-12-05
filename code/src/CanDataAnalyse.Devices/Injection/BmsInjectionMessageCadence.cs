using System.Globalization;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Devices.Injection;

public sealed record BmsInjectionDataAvailabilitySnapshot(double ExpectedPeriodMilliseconds, double AllowedPeriodDeviationPercent,
    int RequiredConsecutiveIntervals, int ConsecutiveExceededIntervals, bool IsInsufficient,
    decimal? LastIntervalMilliseconds, decimal? LastSampleSeconds);

internal sealed class BmsInjectionMessageCadence
{
    private readonly TestInjectionDataAvailability policy;
    private readonly double periodMilliseconds;
    private readonly decimal period, threshold;
    private decimal last;
    private decimal? lastSample, interval;
    private int streak;

    internal BmsInjectionMessageCadence(TestInjectionDataAvailability policy, double periodMilliseconds, decimal start, decimal? initialSample = null)
    {
        if (!double.IsFinite(policy.AllowedPeriodDeviationPercent) || policy.AllowedPeriodDeviationPercent < 0 || policy.ConsecutiveExceededIntervals < 1)
            throw new ArgumentOutOfRangeException(nameof(policy));
        this.policy = policy; this.periodMilliseconds = periodMilliseconds;
        period = Exact(periodMilliseconds) / 1000;
        threshold = checked(period * (1 + Exact(policy.AllowedPeriodDeviationPercent) / 100));
        if (period <= 0 || threshold < period) throw new ArgumentOutOfRangeException(nameof(periodMilliseconds));
        last = initialSample ?? start; lastSample = initialSample;
    }

    internal void Observe(decimal seconds)
    {
        if (seconds < last) { lastSample = seconds; return; }
        var gap = seconds - last;
        if (gap > 0)
        {
            interval = gap <= decimal.MaxValue / 1000 ? gap * 1000 : null;
            var missing = MissingIntervals(gap);
            streak = missing == 0 ? 0 : Count((decimal)streak + missing);
            last = seconds;
        }
        lastSample = seconds;
    }

    internal BmsInjectionDataAvailabilitySnapshot At(decimal seconds)
    {
        var count = Count((decimal)streak + MissingIntervals(Math.Max(0, seconds - last)));
        return new(periodMilliseconds, policy.AllowedPeriodDeviationPercent, policy.ConsecutiveExceededIntervals, count,
            lastSample is null || count >= policy.ConsecutiveExceededIntervals, interval, lastSample);
    }

    private int MissingIntervals(decimal elapsed)
    {
        if (elapsed <= threshold) return 0;
        var remaining = elapsed - threshold;
        if (remaining >= period * int.MaxValue) return int.MaxValue;
        return Count(decimal.Ceiling(remaining / period));
    }
    private static int Count(decimal value) => value >= int.MaxValue ? int.MaxValue : (int)value;
    private static decimal Exact(double value)
    {
        var result = decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        if ((double)result != value) throw new ArgumentOutOfRangeException(nameof(value));
        return result;
    }
}
