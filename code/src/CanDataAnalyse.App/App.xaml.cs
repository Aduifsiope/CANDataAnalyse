using System.Configuration;
using System.Data;
using System.Windows;

using System.Globalization;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.CanalystII;
using CanDataAnalyse.Devices.GcUsbCan;
using CanDataAnalyse.Devices.ZlgUsbCanII;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private OnlineCanCompositionRoot? _onlineCan;
    private OnlineCanConsoleWindow? _onlineCanConsole;
    private bool _isExiting;

    internal OnlineCanWorkspaceService OnlineCan =>
        _onlineCan?.Workspace ?? throw new InvalidOperationException(
            "The online CAN runtime has not been initialized.");

    internal OnlineCanWorkspaceService? OnlineCanIfInitialized => _onlineCan?.Workspace;

    internal bool IsExiting => _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        var store = new LanguagePreferenceStore(AppContext.BaseDirectory);
        var language = LanguageResolver.Resolve(
            store.Load(),
            CultureInfo.CurrentUICulture);
        LocalizationRuntime.Initialize(
            new LocalizationService(Resources, language),
            store);
        var clock = new SystemHostClock();
        _onlineCan = OnlineCanCompositionRoot.Create(
            new CanDataAnalyse.Devices.Adapters.ICanDeviceProvider[]
            {
                new CanalystIIDeviceProvider(clock),
                new GcUsbCanDeviceProvider(clock),
                new ZlgUsbCanIIDeviceProvider(clock),
            },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        base.OnStartup(e);
    }

    internal void ShowOnlineCanConsole(Window owner, CanDatabase? database)
    {
        if (_onlineCanConsole is null)
        {
            _onlineCanConsole = new OnlineCanConsoleWindow(OnlineCan)
            {
                Owner = owner,
                Icon = owner.Icon,
            };
        }

        _onlineCanConsole.SetDatabase(database);
        if (!_onlineCanConsole.IsVisible)
        {
            _onlineCanConsole.Show();
        }

        if (_onlineCanConsole.WindowState == WindowState.Minimized)
        {
            _onlineCanConsole.WindowState = WindowState.Normal;
        }

        _onlineCanConsole.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _onlineCanConsole?.AllowApplicationClose();
        _onlineCanConsole?.Close();
        if (_onlineCan is not null)
        {
            _onlineCan.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.OnExit(e);
    }
}

