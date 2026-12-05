using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App;

public partial class MainWindow
{
    private readonly OnlineCanWorkspaceService? _onlineWorkspace;
    private OnlineCanWorkspaceControl? _onlineDeviceWorkspace;
    private DispatcherTimer? _workspaceStatusTimer;
    private enum WorkbenchPage { Analysis, Devices, Injection }
    private WorkbenchPage _selectedWorkspace;
    private bool _workbenchClosed;

    private void InitializeDeviceWorkspaceHost()
    {
        IsVisibleChanged += (_, _) => UpdateWorkspaceActivation();
        Closed += (_, _) =>
        {
            _workbenchClosed = true; _workspaceStatusTimer?.Stop(); _onlineDeviceWorkspace?.Dispose();
        };
        if (_onlineWorkspace is not null)
        {
            _workspaceStatusTimer = new(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
                (_, _) => RefreshGlobalWorkspaceStatus(), Dispatcher);
            _workspaceStatusTimer.Start();
        }
        RefreshGlobalWorkspaceStatus();
    }

    private OnlineCanWorkspaceControl? EnsureOnlineDeviceWorkspace()
    {
        if (_workbenchClosed || _resourceShutdownStarted || _onlineWorkspace is null) return null;
        if (_onlineDeviceWorkspace is not null) return _onlineDeviceWorkspace;
        _onlineDeviceWorkspace = new(_onlineWorkspace) { Name = "OnlineDeviceWorkspace", Visibility = Visibility.Collapsed };
        WorkspacePages.Children.Add(_onlineDeviceWorkspace);
        RegisterName(_onlineDeviceWorkspace.Name, _onlineDeviceWorkspace);
        return _onlineDeviceWorkspace;
    }

    private void SelectOnlineDeviceWorkspace()
    {
        if (_workbenchClosed || _closePending || _resourceShutdownStarted) return;
        if (EnsureOnlineDeviceWorkspace() is null) return;
        SelectWorkspace(WorkbenchPage.Devices);
        UpdateWorkspaceActivation(); RefreshGlobalWorkspaceStatus();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (IsVisible) Activate();
    }

    internal void ShowOnlineDeviceWorkspace(CanDatabase? database, string source)
    {
        var page = EnsureOnlineDeviceWorkspace();
        if (page is null) return;
        page.SetDatabase(database, source);
        SelectOnlineDeviceWorkspace();
    }

    private void SelectCurveWorkspace()
    {
        SelectWorkspace(WorkbenchPage.Analysis);
    }

    private void SelectWorkspace(WorkbenchPage page)
    {
        if (_workbenchClosed || _closePending || _resourceShutdownStarted) return;
        _selectedWorkspace = page;
        AnalysisWorkspace.Visibility = page == WorkbenchPage.Analysis ? Visibility.Visible : Visibility.Collapsed;
        if (_onlineDeviceWorkspace is not null) _onlineDeviceWorkspace.Visibility = page == WorkbenchPage.Devices ? Visibility.Visible : Visibility.Collapsed;
        if (_injectionWorkspace is not null) _injectionWorkspace.Visibility = page == WorkbenchPage.Injection ? Visibility.Visible : Visibility.Collapsed;
        UpdateWorkspaceActivation();
    }

    internal void ShowAnalysisWorkspace()
    {
        SelectCurveWorkspace();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (IsVisible) Activate();
    }

    private void UpdateWorkspaceActivation()
    {
        if (_workbenchClosed) return;
        var visible = IsVisible && WindowState != WindowState.Minimized && !_closePending && !_resourceShutdownStarted;
        AnalysisWorkspace.SetWorkspaceVisible(visible && _selectedWorkspace == WorkbenchPage.Analysis);
        _onlineDeviceWorkspace?.SetWorkspaceVisible(visible && _selectedWorkspace == WorkbenchPage.Devices);
        _injectionWorkspace?.SetWorkspaceVisible(visible && _selectedWorkspace == WorkbenchPage.Injection);
        CurveWorkspaceButton.SetResourceReference(StyleProperty, _selectedWorkspace == WorkbenchPage.Analysis ? "PrimaryCommandButtonStyle" : "RoundedButtonStyle");
        OnlineCanButton.SetResourceReference(StyleProperty, _selectedWorkspace == WorkbenchPage.Devices ? "PrimaryCommandButtonStyle" : "RoundedButtonStyle");
        ProtocolTestButton.SetResourceReference(StyleProperty, _selectedWorkspace == WorkbenchPage.Injection ? "PrimaryCommandButtonStyle" : "RoundedButtonStyle");
    }

    private void GlobalIntegrity_Click(object sender, RoutedEventArgs e)
    {
        SelectOnlineDeviceWorkspace();
        if (_onlineDeviceWorkspace?.FindName("AcknowledgeIntegrityAlertButton") is Button button) button.BringIntoView();
    }

    private void RefreshGlobalWorkspaceStatus()
    {
        if (_workbenchClosed) return;
        var session = _onlineWorkspace?.ActiveSession;
        var snapshot = session?.GetSnapshot();
        var deviceState = snapshot?.DeviceState switch
        {
            CanDeviceSessionState.Open => "已连接",
            CanDeviceSessionState.Faulted => "设备故障",
            CanDeviceSessionState.Closing => "关闭中",
            _ => "未连接",
        };
        var integrity = snapshot?.Integrity switch
        {
            CanSessionIntegrity.Complete => "完整",
            CanSessionIntegrity.TimeContinuityLost => "时间连续性丢失",
            _ => "不完整",
        };
        GlobalDeviceText.Text = session is null ? "设备：未连接" :
            $"{deviceState}：{session.Device.DisplayName} | 运行 {snapshot!.Channels.Count(channel => channel.State == CanChannelState.Running)} 通道 | Rx {snapshot.TotalReceivedFrames:N0} / Tx {snapshot.TotalTransmittedFrames:N0}";
        GlobalDeviceText.Foreground = snapshot?.DeviceState == CanDeviceSessionState.Faulted ? Brushes.Firebrick : Brushes.Black;
        GlobalDeviceText.ToolTip = snapshot is null ? GlobalDeviceText.Text :
            $"{GlobalDeviceText.Text}\n故障通道 {snapshot.Channels.Count(channel => channel.State == CanChannelState.Faulted)}；接收速率 {snapshot.Channels.Sum(channel => channel.ReceiveFramesPerSecond):N0} 帧/s；已知丢帧 {snapshot.Channels.Sum(channel => channel.KnownDeviceDrops):N0}；入口队列 {snapshot.Channels.Sum(channel => channel.IngressQueueDepth):N0}；数据完整性：{integrity}";
        var recording = _onlineWorkspace?.RecordingSnapshot;
        GlobalRecordingButton.Content = recording is null ? "录制：未开始" :
            $"录制：{(recording.IsRecording ? "进行中" : "已停止")} {recording.Duration:hh\\:mm\\:ss}{(recording.IsBacklogged ? " | 积压" : "")}";
        GlobalRecordingButton.ToolTip = recording is null ? "在线设备" :
            $"{recording.CurrentPath}\n已写 {recording.FrameCount:N0} 帧；待写 {recording.PendingFrameCount:N0} / {recording.QueueCapacity:N0}；{(recording.IsComplete ? "完整" : "不完整")}";
        GlobalRecordingButton.Foreground = recording is { IsComplete: false } ? Brushes.Firebrick :
            recording is { IsBacklogged: true } ? Brushes.DarkGoldenrod : Brushes.Black;
        var test = _injectionWorkspace?.Workspace;
        GlobalTestText.Text = test?.IsRunning == true ? "测试：运行中" : test?.IsBusy == true ? "测试：处理中" : "测试：未运行";
        var alert = _onlineWorkspace?.IntegrityAlert;
        var incomplete = snapshot is { Integrity: not CanSessionIntegrity.Complete };
        GlobalIntegrityText.Text = alert?.RequiresAcknowledgement == true ? "完整性告警：待确认" :
            alert?.Diagnostic is not null ? $"告警已确认 | {(incomplete ? "数据不完整" : snapshot is null ? "未连接" : "数据完整")}" :
            snapshot is null ? "数据完整性：未连接" : incomplete ? "数据完整性：不完整" : "数据完整性：完整";
        GlobalIntegrityText.Foreground = alert?.RequiresAcknowledgement == true || incomplete ? Brushes.Firebrick :
            alert?.Diagnostic is not null ? Brushes.DarkGoldenrod : Brushes.Black;
        GlobalIntegrityText.ToolTip = alert?.Diagnostic?.DiagnosticMessage ?? snapshot?.LastError?.DiagnosticMessage;
        GlobalIntegrityButton.Visibility = alert?.Diagnostic is not null || incomplete ? Visibility.Visible : Visibility.Collapsed;
    }
}
