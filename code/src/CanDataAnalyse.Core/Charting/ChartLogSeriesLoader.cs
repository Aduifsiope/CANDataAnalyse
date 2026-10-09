using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Charting;

public sealed class ChartLogSeriesLoader
{
    public async Task<ChartLogSeriesLoadResult> LoadAsync(
        CanDatabase database,
        LogParseRequest request,
        IEnumerable<SelectedSignal> selectedSignals,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default,
        ILogFrameParser? parser = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(selectedSignals);

        var selected = selectedSignals.ToArray();
        var decoder = new SelectedSignalFrameDecoder(database, selected);
        var parseSummary = await (parser ?? LogFrameParserFactory.Create(request.FilePath)).ParseAsync(
            request,
            (frame, _) =>
            {
                decoder.ProcessFrame(frame);
                return ValueTask.CompletedTask;
            },
            progress,
            cancellationToken);
        var decoding = decoder.BuildResult();
        var sources = decoding.Series.Select(series =>
        {
            var message = database.Messages.FirstOrDefault(candidate =>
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
            parseSummary,
            decoding.Summary);
    }
}
