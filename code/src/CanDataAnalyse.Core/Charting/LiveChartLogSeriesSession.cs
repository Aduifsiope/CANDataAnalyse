using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Charting;

public sealed class LiveChartLogSeriesSession
{
    private readonly CanDatabase _database;
    private readonly SelectedSignalFrameDecoder _decoder;
    private readonly IIncrementalLogLineParser _lineParser;
    private readonly string _filePath;
    private readonly System.Text.Encoding _encoding;

    public LiveChartLogSeriesSession(
        CanDatabase database,
        LogParseRequest request,
        IEnumerable<SelectedSignal> selectedSignals)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(selectedSignals);

        _database = database;
        _decoder = new SelectedSignalFrameDecoder(database, selectedSignals);
        _filePath = request.FilePath;
        _encoding = request.CsvTemplate is null
            ? System.Text.Encoding.UTF8
            : new CsvEncodingDetector().Detect(request.FilePath).Encoding;
        _lineParser = CreateLineParser(request, _encoding);
    }

    public async Task<ChartLogSeriesLoadResult> LoadExistingAsync(
        CancellationToken cancellationToken = default)
    {
        var tailReader = new LogTailReader(_filePath, _encoding);
        var end = new FileInfo(_filePath).Length;
        while (tailReader.Position < end)
        {
            var previous = tailReader.Position;
            var result = await tailReader.ReadNewLinesAsync(cancellationToken);
            if (tailReader.Position == previous)
                throw new IOException(result.Message ?? "读取初始日志时文件已更改。");
            foreach (var line in result.Lines) ProcessLine(line);
        }

        return BuildResult(
            LogParseStatus.Completed,
            tailPosition: tailReader.Position,
            pendingTailText: tailReader.PendingText,
            pendingTailBytes: tailReader.PendingBytes);
    }

    public ChartLogSeriesLoadResult AppendLines(IEnumerable<string> lines)
    {
        return AppendLines(lines, displayWindow: null);
    }

    public ChartLogSeriesLoadResult AppendLines(
        IEnumerable<string> lines,
        TimeSpan? displayWindow)
    {
        ArgumentNullException.ThrowIfNull(lines);

        foreach (var line in lines)
        {
            ProcessLine(line);
        }

        return BuildResult(
            LogParseStatus.Completed,
            _decoder.GetFollowWindowStart(displayWindow));
    }

    public ChartLogSeriesLoadResult BuildCurrentResult(TimeSpan? displayWindow) =>
        BuildResult(
            LogParseStatus.Completed,
            _decoder.GetFollowWindowStart(displayWindow));

    private void ProcessLine(string line)
    {
        var result = _lineParser.ParseLine(line);
        if (result.Frame is not null)
        {
            _decoder.ProcessFrame(result.Frame);
        }
    }

    private ChartLogSeriesLoadResult BuildResult(
        LogParseStatus status,
        double? startSeconds = null,
        long tailPosition = 0,
        string pendingTailText = "",
        IReadOnlyList<byte>? pendingTailBytes = null)
    {
        var decoding = _decoder.BuildResult(startSeconds);
        var sources = decoding.Series.Select(series =>
        {
            var message = _database.Messages.FirstOrDefault(candidate =>
                candidate.Id == series.Signal.MessageId &&
                candidate.Format == series.Signal.MessageFormat);
            var signal = message?.Signals.FirstOrDefault(candidate =>
                candidate.Name.Equals(
                    series.Signal.SignalName,
                    StringComparison.Ordinal));
            return new ChartSeriesSource(series, signal?.ValueDescriptions);
        });

        return new ChartLogSeriesLoadResult(
            sources,
            _lineParser.BuildSummary(status),
            decoding.Summary,
            tailPosition,
            pendingTailText,
            pendingTailBytes);
    }

    private static IIncrementalLogLineParser CreateLineParser(
        LogParseRequest request,
        System.Text.Encoding encoding)
    {
        var extension = Path.GetExtension(request.FilePath);
        return extension.Equals(
            ".csv",
            StringComparison.OrdinalIgnoreCase)
            ? CreateCsvLineParser(request, encoding)
            : new AscIncrementalLogLineParser(
                LogTimestampResolver.ForAsc(request.FilePath, encoding));
    }

    private static CsvIncrementalLogLineParser CreateCsvLineParser(
        LogParseRequest request,
        System.Text.Encoding encoding)
    {
        var template = request.CsvTemplate ??
            throw new ArgumentException("CSV 日志跟随必须提供 CSV 模板。", nameof(request));
        CsvTimestampHeaderUnitInspector.EnsureFileCompatible(
            request.FilePath,
            template,
            encoding);
        return new CsvIncrementalLogLineParser(
            template,
            LogTimestampResolver.ForCsv(request.FilePath, template, encoding));
    }
}
