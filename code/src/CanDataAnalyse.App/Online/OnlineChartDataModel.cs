using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.App.Charting;

namespace CanDataAnalyse.App.Online;

internal sealed record OnlineChartUpdate(
    long Revision,
    bool Rebuild,
    IReadOnlyList<OnlineSignalSample> Samples,
    long EvictedSampleCount,
    bool IsIncomplete,
    long? FirstRetainedSequence,
    double? EarliestTimeSeconds,
    double? LatestTimeSeconds,
    int RetainedFrameCount,
    int RetainedSampleCount,
    int PendingSampleCount,
    OnlineChartTimeAnchor? TimeAnchor);

// The frame reader and UI timer never share mutable ScottPlot objects.
internal sealed class OnlineChartDataModel
{
    internal const int DefaultRawFrameCapacity = 100_000;
    internal const int DefaultSampleCapacity = 5_000_000;
    private readonly object _gate;
    private readonly Func<OnlineCanFrame[]>? _retainedFrames;
    private readonly Func<int>? _retainedCapacity;
    private readonly Func<int>? _retainedCount;
    private readonly Func<long?>? _firstRetainedSequence;
    private readonly int _rawFrameCapacity;
    private long _historyTicks;
    private double _historyFloorSeconds = double.NegativeInfinity;
    private readonly Queue<OnlineCanFrame> _rawFrames = new();
    private readonly Queue<OnlineSignalSample> _samples = new();
    private readonly Queue<OnlineSignalSample> _pending = new();
    private readonly Queue<OnlineCanFrame> _backfillFrames = new();
    private readonly int _backfillFrameCapacity;
    private bool _backfillOverflow;
    private readonly ISignalDecoder? _signalDecoder;
    private OnlineDisplaySource? _source;
    private OnlineSignalSampleDecoder? _decoder;
    private string? _timeDomain;
    private long _timeEpoch;
    private long _revision;
    private long _selectionGeneration;
    private long _historyGeneration;
    private long _lastAcceptedSequence;
    private long _segmentStartSequence;
    private long _sampleEvictionCount;
    private double? _latestSampleTime;
    private bool _isRebuilding;
    private bool _isIncomplete;
    private readonly Func<DateTimeOffset> _localClock;
    private bool _displayTimelineActive;
    private OnlineChartTimeAnchor? _timeAnchor;

    public int RawFrameCapacity => _retainedCapacity?.Invoke() ?? _rawFrameCapacity;
    public void MarkIncomplete()
    {
        lock (_gate) _isIncomplete = true;
    }
    public int SampleCapacity { get; }
    public TimeSpan HistoryDuration => TimeSpan.FromTicks(Interlocked.Read(ref _historyTicks));

    public OnlineChartDataModel(
        int rawFrameCapacity = DefaultRawFrameCapacity,
        int sampleCapacity = DefaultSampleCapacity,
        TimeSpan? historyDuration = null,
        ISignalDecoder? signalDecoder = null,
        Func<DateTimeOffset>? localClock = null,
        int backfillFrameCapacity = DefaultRawFrameCapacity,
        object? synchronizationGate = null,
        Func<OnlineCanFrame[]>? retainedFrames = null,
        Func<int>? retainedCapacity = null,
        Func<int>? retainedCount = null,
        Func<long?>? firstRetainedSequence = null)
    {
        if (rawFrameCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(rawFrameCapacity));
        if (sampleCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(sampleCapacity));
        if (backfillFrameCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(backfillFrameCapacity));
        _gate = synchronizationGate ?? new object();
        _retainedFrames = retainedFrames;
        _retainedCapacity = retainedCapacity;
        _retainedCount = retainedCount;
        _firstRetainedSequence = firstRetainedSequence;
        _rawFrameCapacity = rawFrameCapacity;
        SampleCapacity = sampleCapacity;
        _signalDecoder = signalDecoder;
        _backfillFrameCapacity = backfillFrameCapacity;
        _localClock = localClock ?? (() => DateTimeOffset.Now);
        _historyTicks = (historyDuration ?? TimeSpan.FromMinutes(30)).Ticks;
        if (HistoryDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(historyDuration));
    }

    public void SetHistoryDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromMinutes(1) || duration > TimeSpan.FromHours(4))
            throw new ArgumentOutOfRangeException(nameof(duration));
        lock (_gate)
        {
            if (duration == HistoryDuration) return;
            Interlocked.Exchange(ref _historyTicks, duration.Ticks);
            TrimSamples();
            _revision++;
        }
    }

    public void ClearRetainedHistory()
    {
        lock (_gate)
        {
            _rawFrames.Clear();
            _samples.Clear();
            _pending.Clear();
            _backfillFrames.Clear();
            _backfillOverflow = false;
            _historyGeneration++;
            _latestSampleTime = null;
            _historyFloorSeconds = double.NegativeInfinity;
            _revision++;
        }
    }

    private OnlineCanFrame[] CaptureHistory() => _retainedFrames?.Invoke() ?? _rawFrames.ToArray();

    public void SetSource(OnlineDisplaySource? source)
    {
        lock (_gate)
        {
            if (_source == source) return;
            _source = source;
            _revision++;
            _selectionGeneration++;
            _decoder = null;
            _rawFrames.Clear();
            _samples.Clear();
            _pending.Clear();
            _backfillFrames.Clear();
            _backfillOverflow = false;
            _timeDomain = null;
            _timeEpoch = 0;
            _timeAnchor = null;
            _lastAcceptedSequence = source?.StartAfterSequence ?? 0;
            _segmentStartSequence = _lastAcceptedSequence + 1;
            _sampleEvictionCount = 0;
            _latestSampleTime = null;
            _historyFloorSeconds = double.NegativeInfinity;
            _isRebuilding = false;
            _isIncomplete = false;
        }
    }

    public void BeginDisplayTimeline()
    {
        lock (_gate)
        {
            _displayTimelineActive = true;
            _timeAnchor = null;
            _revision++;
        }
    }

    public void EndDisplayTimeline()
    {
        lock (_gate)
        {
            _displayTimelineActive = false;
            _timeAnchor = null;
        }
    }

    public async Task SetSelectionAsync(
        CanDatabase database,
        IReadOnlyList<SelectedSignal> signals,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(signals);
        OnlineCanFrame[] snapshot;
        long selectionGeneration;
        long historyGeneration;
        long highWater;
        long segmentStart;
        string? domain;
        long epoch;
        lock (_gate)
        {
            selectionGeneration = ++_selectionGeneration;
            historyGeneration = _historyGeneration;
            _revision++;
            snapshot = CaptureHistory();
            highWater = _lastAcceptedSequence;
            segmentStart = _segmentStartSequence;
            domain = _timeDomain;
            epoch = _timeEpoch;
            _decoder = null;
            _samples.Clear();
            _pending.Clear();
            _sampleEvictionCount = 0;
            _latestSampleTime = null;
            _isRebuilding = true;
            _backfillFrames.Clear();
            _backfillOverflow = false;
        }

        try
        {
            var decoder = new OnlineSignalSampleDecoder(database, signals, _signalDecoder);
            var rebuilt = new Queue<OnlineSignalSample>();
            long rebuiltEvictions = 0;
            double? latestTime = null;
            var backwardTime = false;
            var rebuiltSegmentStart = segmentStart;
            while (true)
            {
                var frames = snapshot;
                var currentDomain = domain;
                var currentEpoch = epoch;
                var currentSegmentStart = segmentStart;
                await Task.Run(() =>
                {
                    foreach (var frame in frames)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (frame.SessionSequence >= currentSegmentStart &&
                            frame.DeviceTimeDomainId == currentDomain &&
                            frame.DeviceTimeEpoch == currentEpoch)
                            decoder.Decode(frame.Frame, frame.SessionSequence,
                                frame.DeviceRelativeTimeSeconds, sample =>
                                {
                                    if (latestTime is { } previous && sample.TimeSeconds < previous)
                                    {
                                        rebuilt.Clear();
                                        currentSegmentStart = sample.SessionSequence;
                                        rebuiltSegmentStart = sample.SessionSequence;
                                        backwardTime = true;
                                    }
                                    rebuilt.Enqueue(sample);
                                    latestTime = sample.TimeSeconds;
                                    while (rebuilt.Count > SampleCapacity ||
                                           rebuilt.TryPeek(out var oldest) &&
                                           oldest.TimeSeconds < sample.TimeSeconds - HistoryDuration.TotalSeconds)
                                    {
                                        var sequence = rebuilt.Peek().SessionSequence;
                                        do { rebuilt.Dequeue(); rebuiltEvictions++; }
                                        while (rebuilt.TryPeek(out var next) && next.SessionSequence == sequence);
                                    }
                                });
                    }
                }, cancellationToken).ConfigureAwait(false);

                lock (_gate)
                {
                    if (selectionGeneration != _selectionGeneration) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_historyGeneration != historyGeneration ||
                        _timeDomain != domain || _timeEpoch != epoch ||
                        _segmentStartSequence != segmentStart)
                    {
                        // Clearing invalidates both decoded history and in-flight catch-up.
                        historyGeneration = _historyGeneration;
                        snapshot = CaptureHistory();
                        highWater = _lastAcceptedSequence;
                        segmentStart = _segmentStartSequence;
                        domain = _timeDomain;
                        epoch = _timeEpoch;
                        _backfillFrames.Clear();
                        _backfillOverflow = false;
                        rebuilt.Clear();
                        rebuiltEvictions = 0;
                        latestTime = null;
                        backwardTime = false;
                        rebuiltSegmentStart = segmentStart;
                        continue;
                    }

                    if (_backfillOverflow)
                    {
                        _isIncomplete = true;
                        throw new InvalidOperationException("Online signal backfill overflowed; select the signals again to rebuild retained history.");
                    }
                    if (_backfillFrames.Count > 0)
                    {
                        snapshot = _backfillFrames.ToArray();
                        _backfillFrames.Clear();
                        continue;
                    }
                    var firstRetainedSequence = _firstRetainedSequence is not null
                        ? _firstRetainedSequence() ?? long.MaxValue
                        : _rawFrames.TryPeek(out var firstFrame) ? firstFrame.SessionSequence : long.MaxValue;
                    _decoder = decoder;
                    _samples.Clear();
                    _pending.Clear();
                    _sampleEvictionCount = rebuiltEvictions;
                    _latestSampleTime = null;
                    if (backwardTime) _historyFloorSeconds = double.NegativeInfinity;
                    foreach (var sample in rebuilt)
                    {
                        // Only historical snapshot frames follow raw-ring eviction. New
                        // frames captured after S survive until the atomic handoff.
                        if (sample.SessionSequence > highWater || sample.SessionSequence >= firstRetainedSequence)
                            RetainSample(sample);
                    }
                    if (backwardTime)
                    {
                        _segmentStartSequence = rebuiltSegmentStart;
                        _isIncomplete = true;
                    }
                    _isRebuilding = false;
                    return;
                }
            }
        }
        catch
        {
            lock (_gate)
            {
                if (selectionGeneration == _selectionGeneration)
                {
                    _isRebuilding = false;
                    _backfillFrames.Clear();
                    _revision++;
                }
            }
            throw;
        }
    }

    public void Append(OnlineCanFrame frame)
    {
        lock (_gate)
        {
            if (_source is null || !_source.Accepts(frame) ||
                frame.SessionSequence <= _lastAcceptedSequence)
                return;

            _lastAcceptedSequence = frame.SessionSequence;
            if (frame.DeviceRelativeTimeSeconds.HasValue &&
                frame.DeviceTimeDomainId is { } domain &&
                (_timeDomain != domain || _timeEpoch != frame.DeviceTimeEpoch))
            {
                _timeDomain = domain;
                _timeEpoch = frame.DeviceTimeEpoch;
                _timeAnchor = null;
                _segmentStartSequence = frame.SessionSequence;
                _samples.Clear();
                _pending.Clear();
                _latestSampleTime = null;
                _historyFloorSeconds = double.NegativeInfinity;
                _revision++;
            }

            if (_displayTimelineActive && _timeAnchor is null &&
                frame.DeviceRelativeTimeSeconds is { } deviceSeconds &&
                double.IsFinite(deviceSeconds) && frame.DeviceTimeDomainId is not null)
            {
                _timeAnchor = new OnlineChartTimeAnchor(_localClock(), deviceSeconds);
                _revision++;
            }

            if (_retainedFrames is null)
            {
                _rawFrames.Enqueue(frame);
                if (_rawFrames.Count > RawFrameCapacity) _rawFrames.Dequeue();
            }

            if (_isRebuilding)
            {
                if (_backfillFrames.Count < _backfillFrameCapacity)
                    _backfillFrames.Enqueue(frame);
                else
                    _backfillOverflow = true;
            }
            if (!_isRebuilding && frame.DeviceTimeDomainId == _timeDomain &&
                frame.DeviceTimeEpoch == _timeEpoch)
                _decoder?.Decode(frame.Frame, frame.SessionSequence,
                    frame.DeviceRelativeTimeSeconds, RetainSample);
        }
    }

    public OnlineChartUpdate Drain(long lastRevision, int maximumSamples)
    {
        if (maximumSamples <= 0) throw new ArgumentOutOfRangeException(nameof(maximumSamples));
        lock (_gate)
        {
            var rebuild = lastRevision != _revision;
            IReadOnlyList<OnlineSignalSample> output;
            if (rebuild)
            {
                output = _samples.ToArray();
                _pending.Clear();
            }
            else
            {
                var batch = new List<OnlineSignalSample>(Math.Min(maximumSamples, _pending.Count));
                var firstRetainedSequence = _samples.TryPeek(out var firstRetained)
                    ? firstRetained.SessionSequence
                    : long.MaxValue;
                while (batch.Count < maximumSamples && _pending.TryDequeue(out var sample))
                {
                    if (sample.SessionSequence >= firstRetainedSequence)
                        batch.Add(sample);
                }
                output = batch;
            }

            return new OnlineChartUpdate(
                _revision, rebuild,
                _displayTimelineActive && _timeAnchor is null ? Array.Empty<OnlineSignalSample>() : output,
                _sampleEvictionCount, _isIncomplete,
                _samples.TryPeek(out var firstSample) ? firstSample.SessionSequence : null,
                _samples.TryPeek(out var first) ? first.TimeSeconds : null,
                _latestSampleTime,
                _retainedCount?.Invoke() ?? _rawFrames.Count, _samples.Count, _pending.Count, _timeAnchor);
        }
    }

    private void RetainSample(OnlineSignalSample sample)
    {
        if (_latestSampleTime.HasValue && sample.TimeSeconds < _latestSampleTime.Value)
        {
            _segmentStartSequence = sample.SessionSequence;
            _samples.Clear();
            _pending.Clear();
            _historyFloorSeconds = double.NegativeInfinity;
            _isIncomplete = true;
            _revision++;
        }
        _samples.Enqueue(sample);
        _pending.Enqueue(sample);
        _latestSampleTime = sample.TimeSeconds;
        TrimSamples();
        while (_pending.Count > SampleCapacity)
        {
            _pending.Dequeue();
            _isIncomplete = true;
            _revision++;
        }
    }

    private void TrimSamples()
    {
        var oldestAllowed = Math.Max(_historyFloorSeconds,
            (_latestSampleTime ?? double.NegativeInfinity) - HistoryDuration.TotalSeconds);
        _historyFloorSeconds = oldestAllowed;
        while (_samples.Count > SampleCapacity ||
               _samples.TryPeek(out var oldest) && oldest.TimeSeconds < oldestAllowed)
        {
            var oldestSequence = _samples.Peek().SessionSequence;
            do
            {
                _samples.Dequeue();
                _sampleEvictionCount++;
            }
            while (_samples.TryPeek(out var next) && next.SessionSequence == oldestSequence);
        }
        while (_pending.TryPeek(out var pending) && pending.TimeSeconds < oldestAllowed)
            _pending.Dequeue();
    }
}
