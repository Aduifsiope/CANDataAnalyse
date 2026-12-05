using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

public sealed class SelectedSignalFrameDecoder
{
    private readonly ISignalDecoder _signalDecoder;
    private readonly IReadOnlyDictionary<MessageKey, CanMessageDefinition> _messages;
    private readonly IReadOnlyList<SeriesAccumulator> _series;
    private readonly IReadOnlyDictionary<MessageKey, IReadOnlyList<SeriesAccumulator>> _seriesByMessage;
    private readonly HashSet<uint> _unknownCanIds = new();
    private readonly HashSet<ObservedMessageKey> _observedMessages = new();
    private long _totalFrames;
    private long _unknownFrameCount;
    private long _decodeFailureCount;
    private long _protocolMismatchFrameCount;
    private long _compatibleProtocolMatchCount;
    private double? _earliestDecodedTimestampSeconds;
    private double? _latestDecodedTimestampSeconds;

    public SelectedSignalFrameDecoder(
        CanDatabase database,
        IEnumerable<SelectedSignal> selectedSignals,
        ISignalDecoder? signalDecoder = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(selectedSignals);

        _signalDecoder = signalDecoder ?? new CanSignalDecoder();
        _messages = database.Messages.ToDictionary(
            message => new MessageKey(message.Id, message.Format));

        var selected = selectedSignals.ToArray();
        var duplicate = selected
            .GroupBy(signal => new SeriesKey(signal.MessageId, signal.MessageFormat, signal.SignalName))
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"Selected signal '{duplicate.Key.SignalName}' is duplicated.",
                nameof(selectedSignals));
        }

        _series = selected
            .Select(CreateAccumulator)
            .ToArray();
        _seriesByMessage = _series
            .Where(series => series.Definition is not null)
            .GroupBy(series => new MessageKey(
                series.Selection.MessageId,
                series.Selection.MessageFormat))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<SeriesAccumulator>)group.ToArray());
    }

    public void ProcessFrame(CanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _totalFrames++;

        var messageKey = new MessageKey(frame.Id, frame.Format);
        if (!_messages.TryGetValue(messageKey, out var message))
        {
            _unknownFrameCount++;
            _unknownCanIds.Add(frame.Id);
            return;
        }

        var matchKind = CanFrameMessageMatcher.Match(frame, message);
        if (matchKind == CanFrameMessageMatchKind.ProtocolMismatch)
        {
            _protocolMismatchFrameCount++;
            return;
        }

        if (matchKind == CanFrameMessageMatchKind.CompatibleMatch)
        {
            _compatibleProtocolMatchCount++;
        }

        _observedMessages.Add(new ObservedMessageKey(frame.Id, frame.Format));

        if (!_seriesByMessage.TryGetValue(messageKey, out var selectedSeries))
        {
            return;
        }

        foreach (var series in selectedSeries)
        {
            if (!CanSignalMultiplexingEvaluator.IsActive(
                    frame,
                    series.Message!,
                    series.Definition!,
                    _signalDecoder))
            {
                continue;
            }

            var decoded = _signalDecoder.Decode(frame, series.Definition!);
            if (!decoded.IsSupported ||
                decoded.PhysicalValue is null ||
                !double.IsFinite(decoded.PhysicalValue.Value))
            {
                _decodeFailureCount++;
                continue;
            }

            series.Timestamps.Add(frame.TimestampSeconds);
            series.Values.Add(decoded.PhysicalValue.Value);
            series.RawValues.Add(decoded.RawValue);
            _earliestDecodedTimestampSeconds = _earliestDecodedTimestampSeconds.HasValue
                ? Math.Min(_earliestDecodedTimestampSeconds.Value, frame.TimestampSeconds)
                : frame.TimestampSeconds;
            _latestDecodedTimestampSeconds = _latestDecodedTimestampSeconds.HasValue
                ? Math.Max(_latestDecodedTimestampSeconds.Value, frame.TimestampSeconds)
                : frame.TimestampSeconds;
        }
    }

    public SignalDecodingResult BuildResult(double? startSeconds = null)
    {
        var snapshots = _series
            .Select(series => CreateSnapshot(series, startSeconds))
            .ToArray();
        var missing = snapshots
            .Where(series => series.Values.Count == 0)
            .Select(series => series.Signal)
            .ToArray();
        var summary = new SignalDecodingSummary(
            _totalFrames,
            _unknownFrameCount,
            _unknownCanIds,
            _decodeFailureCount,
            missing,
            _observedMessages,
            _protocolMismatchFrameCount,
            _compatibleProtocolMatchCount);

        return new SignalDecodingResult(snapshots, summary);
    }

    public double? GetFollowWindowStart(TimeSpan? window)
    {
        if (window is null ||
            !_earliestDecodedTimestampSeconds.HasValue ||
            !_latestDecodedTimestampSeconds.HasValue)
        {
            return null;
        }

        var duration = window.Value.TotalSeconds;
        if (duration <= 0 ||
            _latestDecodedTimestampSeconds.Value -
            _earliestDecodedTimestampSeconds.Value <= duration)
        {
            return null;
        }

        return _latestDecodedTimestampSeconds.Value - duration;
    }

    private SeriesAccumulator CreateAccumulator(SelectedSignal selection)
    {
        var key = new MessageKey(selection.MessageId, selection.MessageFormat);
        CanSignalDefinition? definition = null;
        if (_messages.TryGetValue(key, out var message))
        {
            definition = message.Signals.FirstOrDefault(
                signal => signal.Name.Equals(selection.SignalName, StringComparison.Ordinal));
        }

        return new SeriesAccumulator(selection, message, definition);
    }

    private static SignalTimeSeries CreateSnapshot(
        SeriesAccumulator series,
        double? startSeconds)
    {
        if (!startSeconds.HasValue)
        {
            return new SignalTimeSeries(
                series.Selection,
                series.Timestamps,
                series.Values,
                series.RawValues);
        }

        var timestamps = new List<double>();
        var values = new List<double>();
        var rawValues = new List<long?>();
        for (var index = 0; index < series.Timestamps.Count; index++)
        {
            if (series.Timestamps[index] < startSeconds.Value)
            {
                continue;
            }

            timestamps.Add(series.Timestamps[index]);
            values.Add(series.Values[index]);
            rawValues.Add(series.RawValues[index]);
        }

        return new SignalTimeSeries(
            series.Selection,
            timestamps,
            values,
            rawValues);
    }

    private readonly record struct MessageKey(uint Id, CanFrameFormat Format);

    private readonly record struct SeriesKey(
        uint Id,
        CanFrameFormat Format,
        string SignalName);

    private sealed class SeriesAccumulator
    {
        public SeriesAccumulator(
            SelectedSignal selection,
            CanMessageDefinition? message,
            CanSignalDefinition? definition)
        {
            Selection = selection;
            Message = message;
            Definition = definition;
        }

        public SelectedSignal Selection { get; }

        public CanMessageDefinition? Message { get; }

        public CanSignalDefinition? Definition { get; }

        public List<double> Timestamps { get; } = new();

        public List<double> Values { get; } = new();

        public List<long?> RawValues { get; } = new();
    }
}
