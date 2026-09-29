using System.Windows.Threading;

namespace CanDataAnalyse.App.Online;

// Input priority is gated by pending native messages in WPF. Render work uses the
// foreground queue; coalescing and the minimum interval keep input responsive.
internal sealed class OnlineDisplayRefreshScheduler : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _refresh;
    private readonly DispatcherTimer _deferred;
    private int _enabled;
    private int _disposed;
    private int _pending;
    private long _requests;
    private long _nextRefresh;

    public OnlineDisplayRefreshScheduler(Dispatcher dispatcher, Action refresh)
    {
        _dispatcher = dispatcher;
        _refresh = refresh;
        _deferred = new DispatcherTimer(DispatcherPriority.Render, dispatcher);
        _deferred.Tick += (_, _) => { _deferred.Stop(); Run(); };
    }

    public void SetEnabled(bool enabled)
    {
        _dispatcher.VerifyAccess();
        Volatile.Write(ref _enabled, enabled ? 1 : 0);
        if (enabled) Request();
    }

    public void Request()
    {
        Interlocked.Increment(ref _requests);
        if (Volatile.Read(ref _enabled) == 0 || Volatile.Read(ref _disposed) != 0 ||
            Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Run));
    }

    private void Run()
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _enabled) == 0)
        {
            Interlocked.Exchange(ref _pending, 0);
            return;
        }
        var now = Environment.TickCount64;
        if (now < _nextRefresh)
        {
            _deferred.Interval = TimeSpan.FromMilliseconds(_nextRefresh - now);
            _deferred.Start();
            return;
        }
        var requests = Interlocked.Read(ref _requests);
        try
        {
            _refresh();
            _nextRefresh = Environment.TickCount64 + 16;
        }
        finally
        {
            Interlocked.Exchange(ref _pending, 0);
            if (Interlocked.Read(ref _requests) != requests) Request();
        }
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        Volatile.Write(ref _disposed, 1);
        _deferred.Stop();
    }
}
