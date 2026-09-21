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
    OnlineCanFrame[] Frames, OnlineAggregateSnapshot[] Aggregates);

// Owned exclusively by the display worker. No WPF objects or callbacks belong here.
internal sealed class OnlineCanDisplayModel
{
    internal const int Capacity = 20_000;
    private readonly Queue<OnlineCanFrame> _history = new(Capacity);
    private readonly Dictionary<Key, Aggregate> _aggregates = new();
    private readonly Queue<Key> _aggregateOrder = new();
    private Guid? _session;
    private long _revision;

    public long LastSequence { get; private set; }

    public void Clear()
    {
        _history.Clear();
        _aggregates.Clear();
        _aggregateOrder.Clear();
        LastSequence = 0;
        _revision++;
    }

    public void Append(IReadOnlyList<OnlineCanFrame> frames, long now)
    {
        foreach (var frame in frames)
        {
            if (_session != frame.SessionId)
            {
                Clear();
                _session = frame.SessionId;
            }

            if (_history.Count == Capacity) _history.Dequeue();
            _history.Enqueue(frame);
            LastSequence = frame.SessionSequence;
            var key = Key.From(frame);
            if (!_aggregates.TryGetValue(key, out var aggregate))
            {
                if (_aggregates.Count == Capacity)
                    _aggregates.Remove(_aggregateOrder.Dequeue());
                aggregate = new Aggregate(frame);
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
            var filtered = _aggregateOrder.Select(key => _aggregates[key])
                .Where(item => Matches(item.Frame, query));
            var matches = Sort(filtered, query, item => query.SortMember switch
            {
                "Count" => item.Count,
                "PeriodText" => item.Period ?? double.NegativeInfinity,
                _ => SortValue(item.Frame, query.SortMember)
            }).ToArray();
            var offset = Math.Clamp(query.Offset, 0, Math.Max(0, matches.Length - size));
            return new(_revision, queryRevision, matches.Length, offset, [],
                matches.Skip(offset).Take(size).Select(item => item.Snapshot()).ToArray());
        }

        var frames = Sort(_history.Where(frame => Matches(frame, query)), query,
            frame => SortValue(frame, query.SortMember)).ToArray();
        var start = query.Follow ? Math.Max(0, frames.Length - size) : query.Offset;
        if (!query.Follow && query.AnchorSequence is { } anchor)
        {
            var index = Array.FindIndex(frames, frame => frame.SessionSequence == anchor);
            start = index < 0 ? 0 : index;
        }
        start = Math.Clamp(start, 0, Math.Max(0, frames.Length - size));
        return new(_revision, queryRevision, frames.Length, start,
            frames.Skip(start).Take(size).ToArray(), []);
    }

    private static bool Matches(OnlineCanFrame frame, OnlineDisplayQuery query) =>
        (query.Channel is null || query.Channel == frame.ChannelIndex) &&
        (query.Direction is null || query.Direction == frame.Direction) &&
        (query.Id.Length == 0 || ("0x" + frame.Frame.Id.ToString(
            frame.Frame.Format == CanFrameFormat.Standard ? "X3" : "X8"))
            .Contains(query.Id, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<T> Sort<T>(IEnumerable<T> source, OnlineDisplayQuery query,
        Func<T, IComparable> selector) => query.SortMember is null ? source :
        query.SortDescending ? source.OrderByDescending(selector) : source.OrderBy(selector);

    private static IComparable SortValue(OnlineCanFrame frame, string? member) => member switch
    {
        "TimeText" or "LastTimeText" => frame.DeviceRelativeTimeSeconds ?? double.NegativeInfinity,
        "ChannelText" => frame.ChannelIndex,
        "DirectionText" => (int)frame.Direction,
        "IdText" => frame.Frame.Id,
        "FormatText" => (int)frame.Frame.Format,
        "KindText" => (int)frame.Frame.Kind,
        "Dlc" => frame.Frame.DlcCode,
        "DataText" => Convert.ToHexString(frame.Frame.Data.ToArray()),
        _ => frame.SessionSequence
    };

    private readonly record struct Key(int Channel, CanFrameDirection Direction,
        uint Id, CanFrameFormat Format, CanFrameKind Kind)
    {
        public static Key From(OnlineCanFrame frame) => new(frame.ChannelIndex,
            frame.Direction, frame.Frame.Id, frame.Frame.Format, frame.Frame.Kind);
    }

    private sealed class Aggregate(OnlineCanFrame first)
    {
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
