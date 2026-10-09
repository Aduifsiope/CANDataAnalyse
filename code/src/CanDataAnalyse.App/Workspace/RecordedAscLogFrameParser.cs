using System.IO;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Workspace;

internal sealed class RecordedAscLogFrameParser(IReadOnlyList<string> volumePaths) : ILogFrameParser
{
    public async Task<LogParseSummary> ParseAsync(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(frameConsumer);
        cancellationToken.ThrowIfCancellationRequested();

        OnlineAscV1RecordingSetSummary verified;
        try
        {
            verified = await Task.Run(
                () => OnlineAscV1RecordingSetReader.Verify(volumePaths,
                    cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new LogParseSummary(LogParseStatus.Canceled,
                0, 0, 0, 0, 0, 0, 0, 0, false);
        }
        if (verified.TimedSegmentCount > 1)
            throw new InvalidDataException(LocalizationRuntime.GetStringOrFallback(
                "Import.RecordingSetMultipleTimelines",
                "记录包含多个不可比较的时间域或纪元，暂不能在同一图表生成曲线。"));
        if (volumePaths.Any(path => !File.Exists(OnlineAscStandardCodec.MetadataPath(path))))
            throw new InvalidDataException(LocalizationRuntime.GetStringOrFallback(
                "Import.LegacyRecordingNeedsConversion",
                "旧版私有 ASC 记录需要先迁移为标准 ASC，才能生成离线曲线。"));

        var totalBytes = volumePaths.Sum(path => new FileInfo(path).Length);
        var consumedBytes = 0L;
        var consumedLines = 0L;
        var parts = new List<LogParseSummary>(volumePaths.Count);
        foreach (var path in volumePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var priorBytes = consumedBytes;
            var priorLines = consumedLines;
            var volumeProgress = progress is null ? null : new ForwardProgress(value =>
            {
                var bytes = priorBytes + value.ProcessedBytes;
                progress.Report(value with
                {
                    ProcessedBytes = bytes,
                    TotalBytes = totalBytes,
                    ProcessedLines = priorLines + value.ProcessedLines,
                    Percent = totalBytes == 0 ? 100 : 100d * bytes / totalBytes,
                });
            });
            var result = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path), frameConsumer, volumeProgress, cancellationToken);
            parts.Add(result);
            consumedBytes += new FileInfo(path).Length;
            consumedLines += result.TotalLines;
            if (result.Status == LogParseStatus.Canceled)
                break;
        }

        return new LogParseSummary(
            parts.Any(part => part.Status == LogParseStatus.Canceled)
                ? LogParseStatus.Canceled : LogParseStatus.Completed,
            parts.Sum(part => part.TotalLines),
            parts.Sum(part => part.DataFrames),
            parts.Sum(part => part.ErrorLines),
            parts.Sum(part => part.IgnoredLines),
            parts.Sum(part => part.RemoteFrames),
            parts.Sum(part => part.ErrorFrames),
            parts.Sum(part => part.TimestampRegressions),
            parts.Sum(part => part.InferredFrameFormats),
            parts.Any(part => part.IsPossiblyOutOfOrder),
            parts.Sum(part => part.ClassicDataFrames),
            parts.Sum(part => part.CanFdDataFrames),
            parts.Sum(part => part.CanFdBitRateSwitchFrames),
            parts.Sum(part => part.CanFdErrorStateIndicatorFrames),
            parts.Sum(part => part.CorrectedTimestampAnomalies));
    }

    private sealed class ForwardProgress(Action<LogParseProgress> report) : IProgress<LogParseProgress>
    {
        public void Report(LogParseProgress value) => report(value);
    }
}
