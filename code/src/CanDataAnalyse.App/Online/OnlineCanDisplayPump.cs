using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Online;

// Latest-page mailbox: a slow/hidden UI cannot enqueue a backlog of dispatcher work.
internal sealed class OnlineCanDisplayPump : IAsyncDisposable
{
    private readonly Func<int, IReadOnlyList<OnlineCanFrame>> _drain;
    private readonly Func<CancellationToken, ValueTask> _waitForData;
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

    public OnlineCanDisplayPump(Func<int, IReadOnlyList<OnlineCanFrame>> drain,
        Func<CancellationToken, ValueTask> waitForData)
    {
        _drain = drain;
        _waitForData = waitForData;
        _worker = Task.Run(RunAsync);
    }

    public OnlineDisplayPage? Latest => Volatile.Read(ref _latest);
    public event EventHandler? PageAvailable;
    public Exception? Failure => Volatile.Read(ref _failure);
    internal long LastSequence => Interlocked.Read(ref _lastSequence);
    internal Task Completion => _worker;

    public long SetQuery(OnlineDisplayQuery query)
    {
        var previous = Volatile.Read(ref _request);
        var next = previous with { Query = query, Revision = previous.Revision + 1 };
        Volatile.Write(ref _request, next);
        if (_queryChanged.CurrentCount == 0) _queryChanged.Release();
        return next.Revision;
    }

    public long Clear()
    {
        var previous = Volatile.Read(ref _request);
        var next = previous with { Revision = previous.Revision + 1, ClearRevision = previous.ClearRevision + 1 };
        Volatile.Write(ref _request, next);
        if (_queryChanged.CurrentCount == 0) _queryChanged.Release();
        return next.Revision;
    }

    private async Task RunAsync()
    {
        var clearRevision = 0L;
        var queryRevision = -1L;
        var nextPublish = 0L;
        var dirty = true;
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                var request = Volatile.Read(ref _request);
                if (request.ClearRevision != clearRevision)
                {
                    _model.Clear();
                    clearRevision = request.ClearRevision;
                    dirty = true;
                }
                var batch = _drain(4096);
                var now = Environment.TickCount64;
                _model.Append(batch, now);
                dirty |= batch.Count != 0;
                Interlocked.Exchange(ref _lastSequence, _model.LastSequence);
                if ((dirty && now >= nextPublish) || queryRevision != request.Revision)
                {
                    Volatile.Write(ref _latest, _model.Read(request.Query, request.Revision));
                    PageAvailable?.Invoke(this, EventArgs.Empty);
                    queryRevision = request.Revision;
                    nextPublish = now + 16;
                    dirty = false;
                }
                if (batch.Count == 0)
                    await WaitForWorkAsync(dirty ? (int)Math.Max(1, nextPublish - Environment.TickCount64) : Timeout.Infinite)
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

    private async Task WaitForWorkAsync(int maximumWaitMilliseconds)
    {
        // Keep the losing wait alive: normal arrivals must not throw cancellation exceptions
        // or register an ever-growing set of channel readers/query waiters.
        _dataReady ??= _waitForData(_cancellation.Token).AsTask();
        _queryReady ??= _queryChanged.WaitAsync(_cancellation.Token);
        var completed = maximumWaitMilliseconds == Timeout.Infinite
            ? await Task.WhenAny(_dataReady, _queryReady).ConfigureAwait(false)
            : await Task.WhenAny(_dataReady, _queryReady,
                Task.Delay(maximumWaitMilliseconds, _cancellation.Token)).ConfigureAwait(false);
        await completed.ConfigureAwait(false);
        if (ReferenceEquals(completed, _dataReady)) _dataReady = null;
        if (ReferenceEquals(completed, _queryReady)) _queryReady = null;
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        await _worker.ConfigureAwait(false);
        _queryChanged.Dispose();
        _cancellation.Dispose();
    }

    private sealed record Request(OnlineDisplayQuery Query, long Revision, long ClearRevision);
}
