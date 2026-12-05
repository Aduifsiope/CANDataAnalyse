using System.Threading.Channels;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Devices.Session;

public enum OnlineFrameDeliveryClass
{
    Complete,
    Display,
    DiagnosticDisplay,
}

public interface IOnlineCanFrameSource
{
    OnlineCanFrameSubscription Subscribe(
        string consumerName,
        int capacity,
        OnlineFrameDeliveryClass deliveryClass,
        OnlineCanFrameFilter? filter = null);
}

public sealed record OnlineCanFrameFilter(int ChannelIndex, CanFrameDirection Direction);

public sealed class OnlineCanFrameSubscription : IDisposable
{
    private readonly object _deliveryGate = new();
    private readonly Action<OnlineCanFrameSubscription> _dispose;
    private readonly OnlineCanFrameFilter? _filter;
    private int _disposed;
    private bool _completed;
    private long _lastEnqueuedSequence;
    private long _rejectedCount;
    private long _firstRejectedSequence;
    private long _lastRejectedSequence;

    internal OnlineCanFrameSubscription(
        string consumerName,
        OnlineFrameDeliveryClass deliveryClass,
        Channel<OnlineCanFrame> channel,
        Action<OnlineCanFrameSubscription> dispose,
        OnlineCanFrameFilter? filter)
    {
        ConsumerName = consumerName;
        DeliveryClass = deliveryClass;
        Channel = channel;
        _dispose = dispose;
        _filter = filter;
    }

    public string ConsumerName { get; }

    public OnlineFrameDeliveryClass DeliveryClass { get; }

    public ChannelReader<OnlineCanFrame> Reader => Channel.Reader;

    public long LastEnqueuedSequence => Interlocked.Read(ref _lastEnqueuedSequence);

    public long RejectedCount => Interlocked.Read(ref _rejectedCount);

    public long? FirstRejectedSequence => Interlocked.Read(ref _rejectedCount) == 0
        ? null : Interlocked.Read(ref _firstRejectedSequence);

    public long? LastRejectedSequence => Interlocked.Read(ref _rejectedCount) == 0
        ? null : Interlocked.Read(ref _lastRejectedSequence);

    internal Channel<OnlineCanFrame> Channel { get; }

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal void RecordDroppedFrame(OnlineCanFrame frame)
    {
        if (Interlocked.Increment(ref _rejectedCount) == 1)
            Interlocked.Exchange(ref _firstRejectedSequence, frame.SessionSequence);
        Interlocked.Exchange(ref _lastRejectedSequence, frame.SessionSequence);
    }

    internal bool TryPublish(OnlineCanFrame frame)
    {
        lock (_deliveryGate)
        {
            if (_completed || _filter is { } filter &&
                (frame.ChannelIndex != filter.ChannelIndex || frame.Direction != filter.Direction)) return false;
            if (Channel.Writer.TryWrite(frame))
            {
                Interlocked.Exchange(ref _lastEnqueuedSequence, frame.SessionSequence);
                return false;
            }
            if (DeliveryClass == OnlineFrameDeliveryClass.Display) return false;
            if (Interlocked.Increment(ref _rejectedCount) == 1)
                Interlocked.Exchange(ref _firstRejectedSequence, frame.SessionSequence);
            Interlocked.Exchange(ref _lastRejectedSequence, frame.SessionSequence);
            return DeliveryClass == OnlineFrameDeliveryClass.Complete;
        }
    }

    internal void Complete(Exception? error = null)
    {
        lock (_deliveryGate)
        {
            _completed = true;
            Channel.Writer.TryComplete(error);
        }
    }

    public void Dispose()
    {
        lock (_deliveryGate)
        {
            if (_disposed != 0) return;
            _disposed = 1;
            _completed = true;
            Channel.Writer.TryComplete();
        }
        // Completion and sequence publication share a gate, so disposal fences the input boundary.
        _dispose(this);
    }
}

public sealed class OnlineCanFrameHub : IOnlineCanFrameSource, IDisposable
{
    private readonly object _gate = new();
    private readonly Action<long> _completeOverflow;
    private readonly Dictionary<string, OnlineCanFrameSubscription> _subscriptions =
        new(StringComparer.Ordinal);
    private bool _completed;

    public OnlineCanFrameHub(Action<long> completeOverflow)
    {
        _completeOverflow = completeOverflow ?? throw new ArgumentNullException(nameof(completeOverflow));
    }

    public OnlineCanFrameSubscription Subscribe(
        string consumerName,
        int capacity,
        OnlineFrameDeliveryClass deliveryClass,
        OnlineCanFrameFilter? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        if (filter is { ChannelIndex: < 0 }) throw new ArgumentOutOfRangeException(nameof(filter));

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_completed, this);
            if (_subscriptions.ContainsKey(consumerName))
            {
                throw new InvalidOperationException($"A subscription named '{consumerName}' already exists.");
            }

            OnlineCanFrameSubscription? subscription = null;
            var channel = Channel.CreateBounded<OnlineCanFrame>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = deliveryClass == OnlineFrameDeliveryClass.Display
                    ? BoundedChannelFullMode.DropOldest
                    : BoundedChannelFullMode.Wait,
            }, dropped => subscription!.RecordDroppedFrame(dropped));
            subscription = new OnlineCanFrameSubscription(
                consumerName,
                deliveryClass,
                channel,
                Remove,
                filter);
            _subscriptions.Add(consumerName, subscription);
            return subscription;
        }
    }

    public void Publish(OnlineCanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        OnlineCanFrameSubscription[] subscriptions;
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            subscriptions = _subscriptions.Values.ToArray();
        }

        foreach (var subscription in subscriptions)
        {
            if (subscription.TryPublish(frame)) _completeOverflow(1);
        }
    }

    public void Complete(Exception? error = null)
    {
        OnlineCanFrameSubscription[] subscriptions;
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            subscriptions = _subscriptions.Values.ToArray();
            _subscriptions.Clear();
        }

        foreach (var subscription in subscriptions)
        {
            subscription.Complete(error);
        }
    }

    public void Dispose() => Complete();

    private void Remove(OnlineCanFrameSubscription subscription)
    {
        lock (_gate)
        {
            _subscriptions.Remove(subscription.ConsumerName);
        }
    }
}
