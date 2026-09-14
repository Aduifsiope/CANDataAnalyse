using System.Threading.Channels;

namespace CanDataAnalyse.Devices.Session;

public enum OnlineFrameDeliveryClass
{
    Complete,
    Display,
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

    internal Channel<OnlineCanFrame> Channel { get; }

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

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
            if (!subscription.Channel.Writer.TryWrite(frame) &&
                subscription.DeliveryClass == OnlineFrameDeliveryClass.Complete &&
                !subscription.IsDisposed)
            {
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
