using System.Diagnostics;

namespace CanDataAnalyse.Core.LogParsing;

internal sealed class LogProgressReporter
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(100);

    private readonly IProgress<LogParseProgress>? _progress;
    private readonly long _totalBytes;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private TimeSpan _lastReport = TimeSpan.MinValue;

    public LogProgressReporter(IProgress<LogParseProgress>? progress, long totalBytes)
    {
        _progress = progress;
        _totalBytes = totalBytes;
    }

    public void Report(long processedBytes, long processedLines, bool force = false)
    {
        if (_progress is null)
        {
            return;
        }

        var elapsed = _stopwatch.Elapsed;
        if (!force && _lastReport != TimeSpan.MinValue && elapsed - _lastReport < MinimumInterval)
        {
            return;
        }

        _lastReport = elapsed;
        var boundedBytes = Math.Clamp(processedBytes, 0, _totalBytes);
        var percent = _totalBytes == 0 ? 100 : boundedBytes * 100d / _totalBytes;
        _progress.Report(new LogParseProgress("解析日志", boundedBytes, _totalBytes, processedLines, percent));
    }
}
