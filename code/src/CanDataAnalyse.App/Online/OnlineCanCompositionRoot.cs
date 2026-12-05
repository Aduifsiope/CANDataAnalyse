using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.App.Online;

internal sealed class OnlineCanCompositionRoot : IAsyncDisposable
{
    private readonly IReadOnlyList<object> _ownedProviders;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private int _disposedProviderCount;

    private OnlineCanCompositionRoot(
        CanDeviceSessionManager sessionManager,
        IReadOnlyList<object> ownedProviders)
    {
        SessionManager = sessionManager;
        Workspace = new OnlineCanWorkspaceService(sessionManager);
        _ownedProviders = ownedProviders;
    }

    public CanDeviceSessionManager SessionManager { get; }

    public OnlineCanWorkspaceService Workspace { get; }

    public static OnlineCanCompositionRoot Create(
        IEnumerable<ICanDeviceProvider> providers,
        IHostClock? clock = null,
        OnlineCanSessionOptions? options = null)
    {
        var providerArray = providers.ToArray();
        return new OnlineCanCompositionRoot(new CanDeviceSessionManager(
            providerArray,
            clock ?? new SystemHostClock(),
            options), providerArray.Cast<object>().ToArray());
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            if (_disposeTask is null || _disposeTask.IsFaulted || _disposeTask.IsCanceled)
                _disposeTask = Task.Run(DisposeCoreAsync);
            return new(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        var result = await Workspace.ShutdownAsync().ConfigureAwait(false);
        if (!result.Succeeded) throw new CanDeviceOperationException(result.Error!);
        await SessionManager.DisposeAsync().ConfigureAwait(false);
        while (_disposedProviderCount < _ownedProviders.Count)
        {
            var provider = _ownedProviders[_ownedProviders.Count - 1 - _disposedProviderCount];
            if (provider is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (provider is IDisposable disposable)
            {
                disposable.Dispose();
            }
            _disposedProviderCount++;
        }
    }
}
