using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Online;

internal sealed record OnlineDisplayQuery(
    int? Channel = null,
    CanFrameDirection? Direction = null,
    string Id = "",
    bool Aggregate = false,
    bool Follow = true,
    int Offset = 0,
    int PageSize = 40,
    long? AnchorSequence = null,
    string? SortMember = null,
    bool SortDescending = false);

internal sealed record OnlineAggregateSnapshot(
    OnlineCanFrame Frame, long Count, double? PeriodSeconds, long[] ChangedUntil);

internal sealed record OnlineDisplayPage(
    long Revision, long QueryRevision, int TotalCount, int Offset,
    OnlineCanFrame[] Frames, OnlineAggregateSnapshot[] Aggregates,
    int RetainedCount = 0, int Capacity = OnlineCanDisplayModel.DefaultCapacity,
    OnlineCanFrame? OldestRetainedFrame = null);

// Owned exclusively by the display worker. No WPF objects or callbacks belong here.
internal sealed class OnlineCanDisplayModel
{
    internal const int MinimumCapacity = 10_000;
    internal const int DefaultCapacity = 100_000;
    internal const int MaximumCapacity = 500_000;
    private OnlineCanFrame?[] _history;
    private OnlineCanFrame?[] _matches;
    private readonly List<Aggregate> _aggregateMatches = new();
    private int _historyStart;
    private int _historyCount;
    private int _matchCount;
    private long _aggregateOrdinal;
    private readonly Dictionary<Key, Aggregate> _aggregates = new();
    private readonly Queue<Key> _aggregateOrder = new();
    private Guid? _session;
    private long _revision;

    public OnlineCanDisplayModel(int capacity = DefaultCapacity)
    {
        ValidateCapacity(capacity);
        _history = new OnlineCanFrame?[capacity];
        _matches = new OnlineCanFrame?[capacity];
    }

    public long LastSequence { get; private set; }
    public int Capacity => _history.Length;
    public int RetainedCount => _historyCount;
    public OnlineCanFrame? OldestFrame => _historyCount == 0 ? null : _history[_historyStart];

    public OnlineCanFrame[] CaptureHistory()
    {
        var frames = new OnlineCanFrame[_historyCount];
        for (var i = 0; i < frames.Length; i++) frames[i] = HistoryAt(i);
        return frames;
    }

    public void SetCapacity(int capacity)
    {
        ValidateCapacity(capacity);
        if (capacity == Capacity) return;

        var history = new OnlineCanFrame?[capacity];
        var retained = Math.Min(_historyCount, capacity);
        for (var i = 0; i < retained; i++)
            history[i] = HistoryAt(_historyCount - retained + i);

        _history = history;
        _matches = new OnlineCanFrame?[capacity];
        _historyStart = 0;
        _historyCount = retained;
        _matchCount = 0;
        _revision++;
    }

    private static void ValidateCapacity(int capacity)
    {
        if (capacity is < MinimumCapacity or > MaximumCapacity)
            throw new ArgumentOutOfRangeException(nameof(capacity));
    }

    public void Clear()
    {
        Array.Clear(_history);
        Array.Clear(_matches);
        _aggregateMatches.Clear();
        _historyStart = _historyCount = _matchCount = 0;
        _aggregateOrdinal = 0;
        _aggregates.Clear();
        _aggregateOrder.Clear();
        LastSequence = 0;
        _revision++;
    }

    public void Append(
        IReadOnlyList<OnlineCanFrame> frames,
        long now,
        OnlineDisplaySource? source = null)
    {
        foreach (var frame in frames)
        {
            if (source is not null && !source.Accepts(frame))
            {
                continue;
            }

            if (_session != frame.SessionId)
            {
                Clear();
                _session = frame.SessionId;
            }

            if (_historyCount == Capacity)
            {
                _history[_historyStart] = frame;
                _historyStart = (_historyStart + 1) % Capacity;
            }
            else
            {
                _history[(_historyStart + _historyCount++) % Capacity] = frame;
            }
            LastSequence = frame.SessionSequence;
            var key = Key.From(frame);
            if (!_aggregates.TryGetValue(key, out var aggregate))
            {
                aggregate = new Aggregate(frame, _aggregateOrdinal++);
                _aggregates.Add(key, aggregate);
                _aggregateOrder.Enqueue(key);
            }
            else
            {
                aggregate.Append(frame, now);
            }
        }
        if (frames.Count != 0) _revision++;
    }

    public OnlineDisplayPage Read(OnlineDisplayQuery query, long queryRevision)
    {
        var size = Math.Clamp(query.PageSize, 1, 128);
        if (query.Aggregate)
        {
            _aggregateMatches.Clear();
            foreach (var key in _aggregateOrder)
            {
                var item = _aggregates[key];
                if (Matches(item.Frame, query)) _aggregateMatches.Add(item);
            }
            if (query.SortMember is not null)
                _aggregateMatches.Sort((left, right) =>
                {
                    var result = query.SortDescending
                        ? CompareAggregates(right, left, query.SortMember)
                        : CompareAggregates(left, right, query.SortMember);
                    return result != 0 ? result : left.Ordinal.CompareTo(right.Ordinal);
                });
            var offset = Math.Clamp(query.Offset, 0, Math.Max(0, _aggregateMatches.Count - size));
            var rows = new OnlineAggregateSnapshot[Math.Min(size, _aggregateMatches.Count)];
            for (var i = 0; i < rows.Length; i++) rows[i] = _aggregateMatches[offset + i].Snapshot();
            return new(_revision, queryRevision, _aggregateMatches.Count, offset, [], rows,
                _historyCount, Capacity, OldestFrame);
        }

        // The normal tail view reads the ring directly. Filter/sort work uses bounded,
        // reusable storage; only the visible page crosses the worker/UI boundary.
        var useMatches = query.Channel is not null || query.Direction is not null ||
            query.Id.Length != 0 || query.SortMember is not null;
        var count = _historyCount;
        if (useMatches)
        {
            count = 0;
            for (var i = 0; i < _historyCount; i++)
            {
                var frame = HistoryAt(i);
                if (Matches(frame, query)) _matches[count++] = frame;
            }
            if (count < _matchCount) Array.Clear(_matches, count, _matchCount - count);
            _matchCount = count;
            if (query.SortMember is not null)
                Array.Sort(_matches, 0, count, Comparer<OnlineCanFrame?>.Create((left, right) =>
                {
                    var result = query.SortDescending
                        ? CompareFrames(right!, left!, query.SortMember)
                        : CompareFrames(left!, right!, query.SortMember);
                    return result != 0 ? result : left!.SessionSequence.CompareTo(right!.SessionSequence);
                }));
        }
        else if (_matchCount != 0)
        {
            Array.Clear(_matches, 0, _matchCount);
            _matchCount = 0;
        }
        var start = query.Follow ? Math.Max(0, count - size) : query.Offset;
        if (!query.Follow && query.AnchorSequence is { } anchor)
        {
            start = 0;
            for (var i = 0; i < count; i++)
                if ((useMatches ? _matches[i]! : HistoryAt(i)).SessionSequence == anchor)
                {
                    start = i;
                    break;
                }
        }
        start = Math.Clamp(start, 0, Math.Max(0, count - size));
        var page = new OnlineCanFrame[Math.Min(size, count)];
        for (var i = 0; i < page.Length; i++)
            page[i] = useMatches ? _matches[start + i]! : HistoryAt(start + i);
        return new(_revision, queryRevision, count, start, page, [],
            _historyCount, Capacity, OldestFrame);
    }

    private OnlineCanFrame HistoryAt(int index) => _history[(_historyStart + index) % Capacity]!;

    private static bool Matches(OnlineCanFrame frame, OnlineDisplayQuery query)
    {
        if (query.Channel is { } channel && channel != frame.ChannelIndex ||
            query.Direction is { } direction && direction != frame.Direction) return false;
        if (query.Id.Length == 0) return true;
        Span<char> id = stackalloc char[10];
        id[0] = '0';
        id[1] = 'x';
        frame.Frame.Id.TryFormat(id[2..], out var length,
            frame.Frame.Format == CanFrameFormat.Standard ? "X3" : "X8");
        return ((ReadOnlySpan<char>)id[..(length + 2)]).Contains(query.Id.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareFrames(OnlineCanFrame left, OnlineCanFrame right, string member) => member switch
    {
        "TimeText" or "LastTimeText" => (left.DeviceRelativeTimeSeconds ?? double.NegativeInfinity)
            .CompareTo(right.DeviceRelativeTimeSeconds ?? double.NegativeInfinity),
        "ChannelText" => left.ChannelIndex.CompareTo(right.ChannelIndex),
        "DirectionText" => ((int)left.Direction).CompareTo((int)right.Direction),
        "IdText" => left.Frame.Id.CompareTo(right.Frame.Id),
        "FormatText" => ((int)left.Frame.Format).CompareTo((int)right.Frame.Format),
        "KindText" => ((int)left.Frame.Kind).CompareTo((int)right.Frame.Kind),
        "Dlc" => left.Frame.DlcCode.CompareTo(right.Frame.DlcCode),
        "DataText" => CompareData(left.Frame.Data, right.Frame.Data),
        _ => left.SessionSequence.CompareTo(right.SessionSequence)
    };

    private static int CompareData(IReadOnlyList<byte> left, IReadOnlyList<byte> right)
    {
        for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
        {
            var result = left[i].CompareTo(right[i]);
            if (result != 0) return result;
        }
        return left.Count.CompareTo(right.Count);
    }

    private static int CompareAggregates(Aggregate left, Aggregate right, string member) => member switch
    {
        "Count" => left.Count.CompareTo(right.Count),
        "PeriodText" => (left.Period ?? double.NegativeInfinity).CompareTo(right.Period ?? double.NegativeInfinity),
        _ => CompareFrames(left.Frame, right.Frame, member)
    };

    private readonly record struct Key(int Channel, CanFrameDirection Direction,
        uint Id, CanFrameFormat Format)
    {
        public static Key From(OnlineCanFrame frame) => new(frame.ChannelIndex,
            frame.Direction, frame.Frame.Id, frame.Frame.Format);
    }

    private sealed class Aggregate(OnlineCanFrame first, long ordinal)
    {
        public long Ordinal { get; } = ordinal;
        public OnlineCanFrame Frame { get; private set; } = first;
        private long _count = 1;
        private double? _period;
        public long Count => _count;
        public double? Period => _period;
        private readonly long[] _changedUntil = new long[64];

        public void Append(OnlineCanFrame frame, long now)
        {
            _period = frame.DeviceRelativeTimeSeconds is { } current &&
                Frame.DeviceRelativeTimeSeconds is { } previous &&
                frame.DeviceTimeDomainId == Frame.DeviceTimeDomainId &&
                frame.DeviceTimeEpoch == Frame.DeviceTimeEpoch && current >= previous
                    ? current - previous : null;
            for (var i = 0; i < frame.Frame.Data.Count; i++)
                if (i >= Frame.Frame.Data.Count || frame.Frame.Data[i] != Frame.Frame.Data[i])
                    _changedUntil[i] = now + 750;
            Frame = frame;
            _count++;
        }

        public OnlineAggregateSnapshot Snapshot() => new(Frame, _count, _period,
            _changedUntil.Take(Frame.Frame.Data.Count).ToArray());
    }
}
