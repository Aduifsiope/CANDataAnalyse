using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Online;

// Latest-page mailbox: a slow/hidden UI cannot enqueue a backlog of dispatcher work.
internal sealed class OnlineCanDisplayPump : IAsyncDisposable
{
    private readonly Func<int, IReadOnlyList<OnlineCanFrame>> _drain;
    private readonly Func<CancellationToken, ValueTask> _waitForData;
    private readonly Func<long> _droppedFrameCount;
    private long _observedDroppedFrameCount;
    private readonly object _requestGate = new();
    private readonly SemaphoreSlim _queryChanged = new(0, 1);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly OnlineCanDisplayModel _model = new();
    private readonly Task _worker;
    private Request _request = new(new(), 0, 0);
    private OnlineDisplayPage? _latest;
    private Exception? _failure;
    private long _lastSequence;
    private Task? _dataReady;
    private Task? _queryReady;
    private bool _disposed;
    private Task? _disposal;

    public OnlineCanDisplayPump(Func<int, IReadOnlyList<OnlineCanFrame>> drain,
        Func<CancellationToken, ValueTask> waitForData,
        OnlineDisplaySource? initialSource = null,
        Func<long>? droppedFrameCount = null)
    {
        _drain = drain;
        _waitForData = waitForData;
        _droppedFrameCount = droppedFrameCount ?? (() => 0);
        Model = new OnlineChartDataModel(synchronizationGate: _requestGate,
            retainedFrames: _model.CaptureHistory,
            retainedCapacity: () => _model.Capacity,
            retainedCount: () => _model.RetainedCount,
            firstRetainedSequence: () => _model.OldestFrame?.SessionSequence);
        Model.SetSource(initialSource);
        _request = _request with { Source = initialSource };
        _worker = Task.Run(RunAsync);
    }

    public OnlineDisplayPage? Latest => Volatile.Read(ref _latest);
    public OnlineChartDataModel Model { get; }
    public event EventHandler? PageAvailable;
    public Exception? Failure => Volatile.Read(ref _failure);
    internal long LastSequence => Interlocked.Read(ref _lastSequence);
    internal Task Completion => _worker;

    public long SetQuery(OnlineDisplayQuery query)
    {
        lock (_requestGate)
        {
            if (_disposed) return _request.Revision;
            var next = _request with { Query = query, Revision = _request.Revision + 1 };
            Volatile.Write(ref _request, next);
            SignalRequestChanged();
            return next.Revision;
        }
    }

    public long Clear()
    {
        lock (_requestGate)
        {
            if (_disposed) return _request.Revision;
            var next = _request with { Revision = _request.Revision + 1, ClearRevision = _request.ClearRevision + 1 };
            Volatile.Write(ref _request, next);
            SignalRequestChanged();
            return next.Revision;
        }
    }

    public long SetSource(OnlineDisplaySource? source)
    {
        lock (_requestGate)
        {
            if (_disposed) return _request.Revision;
            if (_request.Source == source) return _request.Revision;

            _model.Clear();
            Model.SetSource(source);
            _observedDroppedFrameCount = _droppedFrameCount();

            var next = _request with
            {
                Source = source,
                Revision = _request.Revision + 1,
            };
            Volatile.Write(ref _request, next);
            SignalRequestChanged();
            return next.Revision;
        }
    }

    public long SetCapacity(int capacity)
    {
        if (capacity is < OnlineCanDisplayModel.MinimumCapacity or > OnlineCanDisplayModel.MaximumCapacity)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        lock (_requestGate)
        {
            if (_disposed) return _request.Revision;
            if (_request.Capacity == capacity) return _request.Revision;
            _model.SetCapacity(capacity);
            var next = _request with { Capacity = capacity, Revision = _request.Revision + 1 };
            Volatile.Write(ref _request, next);
            SignalRequestChanged();
            return next.Revision;
        }
    }

    private void SignalRequestChanged()
    {
        if (_queryChanged.CurrentCount == 0) _queryChanged.Release();
    }

    private async Task RunAsync()
    {
        var clearRevision = 0L;
        var queryRevision = -1L;
        var capacity = _model.Capacity;
        var nextPublish = 0L;
        var dirty = true;
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                IReadOnlyList<OnlineCanFrame> batch;
                var publish = false;
                var hasSource = false;
                lock (_requestGate)
                {
                    var request = _request;
                    hasSource = request.Source is not null;
                    if (request.Capacity != capacity)
                    {
                        _model.SetCapacity(request.Capacity);
                        capacity = request.Capacity;
                        dirty = true;
                    }
                    if (request.ClearRevision != clearRevision)
                    {
                        _model.Clear();
                        Model.ClearRetainedHistory();
                        clearRevision = request.ClearRevision;
                        dirty = true;
                    }
                    batch = hasSource ? _drain(4096) : Array.Empty<OnlineCanFrame>();
                    var dropped = _droppedFrameCount();
                    if (hasSource && dropped > _observedDroppedFrameCount) Model.MarkIncomplete();
                    _observedDroppedFrameCount = dropped;
                    var now = Environment.TickCount64;
                    var lastSequence = _model.LastSequence;
                    if (request.Source is { } source)
                    {
                        _model.Append(batch, now, source);
                        foreach (var frame in batch) Model.Append(frame);
                    }
                    dirty |= _model.LastSequence != lastSequence;
                    Interlocked.Exchange(ref _lastSequence, _model.LastSequence);
                    if ((dirty && now >= nextPublish) || queryRevision != request.Revision)
                    {
                        Volatile.Write(ref _latest, _model.Read(request.Query, request.Revision));
                        queryRevision = request.Revision;
                        nextPublish = now + 16;
                        dirty = false;
                        publish = true;
                    }
                }
                if (publish) PageAvailable?.Invoke(this, EventArgs.Empty);
                if (batch.Count == 0)
                    await WaitForWorkAsync(
                            dirty ? (int)Math.Max(1, nextPublish - Environment.TickCount64) : Timeout.Infinite,
                            hasSource)
                        .ConfigureAwait(false);
                else
                    await Task.Yield();
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Volatile.Write(ref _failure, exception);
            PageAvailable?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _cancellation.Cancel();
            try { await Task.WhenAll(_dataReady ?? Task.CompletedTask, _queryReady ?? Task.CompletedTask).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
            catch (Exception exception) { Volatile.Write(ref _failure, exception); }
        }
    }

    private async Task WaitForWorkAsync(int maximumWaitMilliseconds, bool listenForData)
    {
        // Keep the losing wait alive: normal arrivals must not throw cancellation exceptions
        // or register an ever-growing set of channel readers/query waiters.
        if (listenForData)
            _dataReady ??= _waitForData(_cancellation.Token).AsTask();
        _queryReady ??= _queryChanged.WaitAsync(_cancellation.Token);
        var completed = listenForData
            ? maximumWaitMilliseconds == Timeout.Infinite
                ? await Task.WhenAny(_dataReady!, _queryReady).ConfigureAwait(false)
                : await Task.WhenAny(_dataReady!, _queryReady,
                    Task.Delay(maximumWaitMilliseconds, _cancellation.Token)).ConfigureAwait(false)
            : maximumWaitMilliseconds == Timeout.Infinite
                ? await Task.WhenAny(_queryReady).ConfigureAwait(false)
                : await Task.WhenAny(_queryReady,
                    Task.Delay(maximumWaitMilliseconds, _cancellation.Token)).ConfigureAwait(false);
        await completed.ConfigureAwait(false);
        if (ReferenceEquals(completed, _dataReady)) _dataReady = null;
        if (ReferenceEquals(completed, _queryReady)) _queryReady = null;
    }

    public ValueTask DisposeAsync()
    {
        lock (_requestGate)
        {
            if (_disposal is null)
            {
                _disposed = true;
                _cancellation.Cancel();
                _disposal = FinishDisposalAsync();
            }
            return new(_disposal);
        }
    }

    private async Task FinishDisposalAsync()
    {
        await _worker.ConfigureAwait(false);
        _queryChanged.Dispose();
        _cancellation.Dispose();
    }

    private sealed record Request(
        OnlineDisplayQuery Query,
        long Revision,
        long ClearRevision,
        OnlineDisplaySource? Source = null,
        int Capacity = OnlineCanDisplayModel.DefaultCapacity);
}
