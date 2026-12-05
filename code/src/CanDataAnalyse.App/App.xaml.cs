using System.Configuration;
using System.Data;
using System.Windows;

using System.Globalization;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.CanalystII;
using CanDataAnalyse.Devices.ChuangXinUsbCanFd;
using CanDataAnalyse.Devices.GcUsbCan;
using CanDataAnalyse.Devices.ZlgUsbCanII;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private OnlineCanCompositionRoot? _onlineCan;
    private bool _isExiting;
    private bool _runtimeShutdownComplete;

    internal async Task<CanOperationResult> ShutdownOnlineAsync()
    {
        try
        {
            if (_onlineCan is not null) await _onlineCan.DisposeAsync();
            _runtimeShutdownComplete = true;
            return CanOperationResult.Success();
        }
        catch (CanDeviceOperationException exception) { return new(false, exception.Error); }
        catch (Exception exception) { return CanOperationResult.Failure(CanDeviceErrorCode.InternalError, exception.Message, exception.GetType().Name); }
    }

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
                new ChuangXinUsbCanFdDeviceProvider(clock),
                new GcUsbCanDeviceProvider(clock),
                new ZlgUsbCanIIDeviceProvider(clock),
            },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        base.OnStartup(e);
    }

    internal void ShowOnlineCanConsole(Window owner, CanDatabase? database)
    {
        var host = owner as MainWindow ?? MainWindow as MainWindow;
        if (host is null) throw new InvalidOperationException("在线设备页面需要主工作台宿主。");
        host.ShowOnlineDeviceWorkspace(database, owner is MainWindow ? "曲线分析" : "当前选择");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        if (_onlineCan is not null && !_runtimeShutdownComplete)
        {
            _onlineCan.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.OnExit(e);
    }
}

