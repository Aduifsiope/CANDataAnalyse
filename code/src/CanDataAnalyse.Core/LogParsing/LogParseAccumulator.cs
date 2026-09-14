using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

internal sealed class LogParseAccumulator
{
    private double? _firstTimestamp;
    private double? _previousTimestamp;

    public long TotalLines { get; private set; }

    public long DataFrames { get; private set; }

    public long ErrorLines { get; private set; }

    public long IgnoredLines { get; private set; }

    public long RemoteFrames { get; private set; }

    public long ErrorFrames { get; private set; }

    public long TimestampRegressions { get; private set; }

    public long InferredFrameFormats { get; private set; }

    public long ClassicDataFrames { get; private set; }

    public long CanFdDataFrames { get; private set; }

    public long CanFdBitRateSwitchFrames { get; private set; }

    public long CanFdErrorStateIndicatorFrames { get; private set; }

    public void CountLine() => TotalLines++;

    public void CountErrorLine() => ErrorLines++;

    public void CountIgnoredLine() => IgnoredLines++;

    public void CountRemoteFrame() => RemoteFrames++;

    public void CountErrorFrame() => ErrorFrames++;

    public void CountInferredFrameFormat() => InferredFrameFormats++;

    public double AddDataFrame(
        double timestamp,
        bool preserveAbsolute = false,
        CanProtocolType protocol = CanProtocolType.ClassicCan,
        bool bitRateSwitch = false,
        bool errorStateIndicator = false)
    {
        _firstTimestamp ??= timestamp;
        if (_previousTimestamp is not null && timestamp < _previousTimestamp.Value)
        {
            TimestampRegressions++;
        }

        _previousTimestamp = timestamp;
        DataFrames++;
        if (protocol == CanProtocolType.CanFd)
        {
            CanFdDataFrames++;
            if (bitRateSwitch)
            {
                CanFdBitRateSwitchFrames++;
            }

            if (errorStateIndicator)
            {
                CanFdErrorStateIndicatorFrames++;
            }
        }
        else
        {
            ClassicDataFrames++;
        }

        return preserveAbsolute ? timestamp : timestamp - _firstTimestamp.Value;
    }

    public LogParseSummary Build(LogParseStatus status)
    {
        var isPossiblyOutOfOrder =
            TimestampRegressions >= 10 &&
            DataFrames > 0 &&
            TimestampRegressions / (double)DataFrames >= 0.01;

        return new LogParseSummary(
            status,
            TotalLines,
            DataFrames,
            ErrorLines,
            IgnoredLines,
            RemoteFrames,
            ErrorFrames,
            TimestampRegressions,
            InferredFrameFormats,
            isPossiblyOutOfOrder,
            ClassicDataFrames,
            CanFdDataFrames,
            CanFdBitRateSwitchFrames,
            CanFdErrorStateIndicatorFrames);
    }
}
