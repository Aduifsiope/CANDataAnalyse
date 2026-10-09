using System.Threading.Channels;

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
        OnlineFrameDeliveryClass deliveryClass);
}

public sealed class OnlineCanFrameSubscription : IDisposable
{
    private readonly Action<OnlineCanFrameSubscription> _dispose;
    private int _disposed;
    private long _lastEnqueuedSequence;
    private long _rejectedCount;
    private long _firstRejectedSequence;
    private long _lastRejectedSequence;

    internal OnlineCanFrameSubscription(
        string consumerName,
        OnlineFrameDeliveryClass deliveryClass,
        Channel<OnlineCanFrame> channel,
        Action<OnlineCanFrameSubscription> dispose)
    {
        ConsumerName = consumerName;
        DeliveryClass = deliveryClass;
        Channel = channel;
        _dispose = dispose;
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

    internal void RecordEnqueued(long sequence) => Interlocked.Exchange(ref _lastEnqueuedSequence, sequence);

    internal void RecordRejected(long sequence)
    {
        if (Interlocked.Increment(ref _rejectedCount) == 1)
            Interlocked.Exchange(ref _firstRejectedSequence, sequence);
        Interlocked.Exchange(ref _lastRejectedSequence, sequence);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _dispose(this);
        }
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
        OnlineFrameDeliveryClass deliveryClass)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_completed, this);
            if (_subscriptions.ContainsKey(consumerName))
            {
                throw new InvalidOperationException($"A subscription named '{consumerName}' already exists.");
            }

            var channel = Channel.CreateBounded<OnlineCanFrame>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = deliveryClass == OnlineFrameDeliveryClass.Display
                    ? BoundedChannelFullMode.DropOldest
                    : BoundedChannelFullMode.Wait,
            });
            var subscription = new OnlineCanFrameSubscription(
                consumerName,
                deliveryClass,
                channel,
                Remove);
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
            if (subscription.Channel.Writer.TryWrite(frame))
            {
                subscription.RecordEnqueued(frame.SessionSequence);
            }
            else if (subscription.DeliveryClass != OnlineFrameDeliveryClass.Display &&
                     !subscription.IsDisposed)
            {
                subscription.RecordRejected(frame.SessionSequence);
                if (subscription.DeliveryClass == OnlineFrameDeliveryClass.Complete)
                    _completeOverflow(1);
            }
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
            subscription.Channel.Writer.TryComplete(error);
        }
    }

    public void Dispose() => Complete();

    private void Remove(OnlineCanFrameSubscription subscription)
    {
        lock (_gate)
        {
            _subscriptions.Remove(subscription.ConsumerName);
        }

        subscription.Channel.Writer.TryComplete();
    }
}
