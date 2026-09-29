namespace CanDataAnalyse.Core.LogParsing;

internal sealed class AscAbsoluteTimestampNormalizer
{
    private const double HundredSeconds = 100;
    private const double CounterWrapSeconds = 4_294_967_296d / 10_000d;
    private double? _previousRawSeconds;
    private double _wrapOffsetSeconds;

    public long CorrectionCount { get; private set; }

    public double Normalize(double rawSeconds)
    {
        var normalized = rawSeconds + _wrapOffsetSeconds;
        if (_previousRawSeconds is double previous && rawSeconds < previous)
        {
            // Recognize the 32-bit 0.1 ms counter wrap and an isolated lost 100-second carry.
            if (previous >= CounterWrapSeconds - 1 &&
                previous < CounterWrapSeconds &&
                rawSeconds is >= 0 and < 1)
            {
                _wrapOffsetSeconds += CounterWrapSeconds;
                normalized = rawSeconds + _wrapOffsetSeconds;
                CorrectionCount++;
            }
            else if (rawSeconds >= 0 &&
                     Math.Floor(previous / HundredSeconds) ==
                     Math.Floor(rawSeconds / HundredSeconds) &&
                     previous % HundredSeconds >= 85 &&
                     rawSeconds % HundredSeconds <= 15 &&
                     rawSeconds + HundredSeconds >= previous)
            {
                normalized += HundredSeconds;
                CorrectionCount++;
            }
        }

        _previousRawSeconds = rawSeconds;
        return normalized;
    }
}
