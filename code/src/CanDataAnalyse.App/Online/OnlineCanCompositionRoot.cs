using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.App.Online;

internal sealed class OnlineCanCompositionRoot : IAsyncDisposable
{
    private OnlineCanCompositionRoot(CanDeviceSessionManager sessionManager)
    {
        SessionManager = sessionManager;
    }

    public CanDeviceSessionManager SessionManager { get; }

    public static OnlineCanCompositionRoot Create(
        IEnumerable<ICanDeviceProvider> providers,
        IHostClock? clock = null,
        OnlineCanSessionOptions? options = null)
    {
        return new OnlineCanCompositionRoot(new CanDeviceSessionManager(
            providers,
            clock ?? new SystemHostClock(),
            options));
    }

    public ValueTask DisposeAsync() => SessionManager.DisposeAsync();
}
