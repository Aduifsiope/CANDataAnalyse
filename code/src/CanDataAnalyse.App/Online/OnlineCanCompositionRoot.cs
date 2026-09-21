using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.App.Online;

internal sealed class OnlineCanCompositionRoot : IAsyncDisposable
{
    private readonly IReadOnlyList<object> _ownedProviders;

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

    public async ValueTask DisposeAsync()
    {
        await Workspace.ShutdownAsync().ConfigureAwait(false);
        await SessionManager.DisposeAsync().ConfigureAwait(false);
        foreach (var provider in _ownedProviders.Reverse())
        {
            if (provider is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (provider is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
