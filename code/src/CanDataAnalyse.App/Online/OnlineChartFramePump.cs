using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Online;

internal sealed class OnlineChartFramePump : IAsyncDisposable
{
    private readonly OnlineCanFrameSubscription _subscription;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _worker;
    private readonly OnlineChartDataModel _model;
    private Exception? _failure;

    public OnlineChartFramePump(IOnlineCanFrameSource frames, OnlineChartDataModel? model = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        _model = model ?? new OnlineChartDataModel();
        _subscription = frames.Subscribe(
            "online-main-chart", 100_000, OnlineFrameDeliveryClass.DiagnosticDisplay);
        _worker = Task.Run(async () =>
        {
            try
            {
                await foreach (var frame in _subscription.Reader
                                   .ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
                    _model.Append(frame);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Volatile.Write(ref _failure, exception);
            }
        });
    }

    public OnlineChartDataModel Model => _model;
    public Exception? Failure => Volatile.Read(ref _failure);
    public long RejectedCount => _subscription.RejectedCount;
    public long? FirstRejectedSequence => _subscription.FirstRejectedSequence;
    public long? LastRejectedSequence => _subscription.LastRejectedSequence;

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        _subscription.Dispose();
        await _worker.ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
