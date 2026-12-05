using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using CanDataAnalyse.App.Windowing;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.App.Online;

public partial class OnlineCanWorkspaceControl : UserControl, IDisposable
{
    private const long StateRefreshIntervalMilliseconds = 250;
    private readonly OnlineCanWorkspaceService _workspace;
    private readonly OnlineAscRecordingPreferenceStore _recordingPreferenceStore = new();
    private OnlineAscRecordingPreferences _recordingPreferences;
    private readonly ObservableCollection<OnlineFrameRow> _frames = new();
    private readonly ObservableCollection<OnlineAggregateFrameRow> _aggregateFrames = new();
    private readonly OnlineCanDisplayPump? _displayPump;
    private readonly OnlineDisplayRefreshScheduler _displayRefresh;
    private OnlineDisplayQuery? _displayQuery;
    private OnlineDisplayPage? _displayPage;
    private OnlineDisplaySource? _shownDisplaySource;
    private long _queryRevision;
    private long? _displayAnchor;
    private string? _displaySort;
    private bool _displaySortDescending;
    private bool _updatingDisplay;
    private bool _initializingChoices = true;
    private int _stateDirty = 1;
    private readonly ObservableCollection<TransmitRunRow> _transmitRuns = new();
    private readonly ObservableCollection<DbcSignalValueRow> _dbcSignalValues = new();
    private readonly ClassicCanMessageEncoder _messageEncoder = new();
    private readonly DispatcherTimer _refreshTimer;
    private CanDatabase? _database;
    private bool _disposed, _workspaceVisible, _hasEnumerated;
    private Window HostWindow => Window.GetWindow(this) ?? throw new InvalidOperationException("设备页面尚未连接到主窗口。");
    private bool _busy;
    private OnlineHistorySettingsWindow? _openSettingsDialog;
    private bool _sendOncePending;
    private Guid? _simplePeriodicDefinitionId;
    private bool _sendPanelExpanded = true;
    private bool _sendPanelWidthInitialized;
    private double _expandedSendPanelWidth = 400;
    private long _nextStateRefreshAt;
    private CanAcceptanceFilter _can1AcceptanceFilter = CanAcceptanceFilter.AcceptAll;
    private CanAcceptanceFilter _can2AcceptanceFilter = CanAcceptanceFilter.AcceptAll;
    private string? _appliedCapabilityDeviceId;

    internal OnlineCanWorkspaceControl(OnlineCanWorkspaceService workspace)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _recordingPreferences = _recordingPreferenceStore.Load();
        InitializeComponent();
        InitializeChoices();
        _initializingChoices = false;
        FrameGrid.ItemsSource = _frames;
        AggregateFrameGrid.ItemsSource = _aggregateFrames;
        TransmitRunsGrid.ItemsSource = _transmitRuns;
        DbcSignalGrid.ItemsSource = _dbcSignalValues;
        InitializeTransmitList();
        _displayRefresh = new OnlineDisplayRefreshScheduler(Dispatcher, () => RefreshTimer_Tick(null, EventArgs.Empty));
        _displayPump = _workspace.DisplayPump;
        _displayPump.PageAvailable += DisplayPump_PageAvailable;
        SyncDisplaySource();
        SubmitDisplayQuery();
        _refreshTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(50),
            DispatcherPriority.Background,
            RefreshTimer_Tick,
            Dispatcher);
        _workspace.StateChanged += Workspace_StateChanged;
        Loaded += async (_, _) =>
        {
            InitializeSendPanelWidth();
            if (_workspaceVisible) await EnsureDevicesListedAsync();
        };
        RefreshState();
        UpdateSendSummary();
    }

    public void SetDatabase(CanDatabase? database, string source = "当前选择")
    {
        _database = database;
        SendDbcSourceText.Text = database is null ? "发送 DBC：未选择" : $"发送 DBC 来源：{source}（{database.Messages.Count} 个报文）";
        if (IsInitialized)
        {
            PopulateDbcMessages();
        }
    }

    private void InitializeChoices()
    {
        FrameViewModeBox.ItemsSource = new[]
        {
            new Choice<OnlineFrameViewMode>(T("OnlineConsole.Choice.Stream", "流水"), OnlineFrameViewMode.Stream),
            new Choice<OnlineFrameViewMode>(T("OnlineConsole.Choice.Aggregate", "聚合"), OnlineFrameViewMode.Aggregate),
        };
        ConfigureChoiceBox(FrameViewModeBox);

        var bitrates = new[]
        {
            20_000, 33_333, 40_000, 50_000, 66_666, 80_000, 83_333,
            100_000, 125_000, 200_000, 250_000, 400_000, 500_000,
            666_000, 800_000, 1_000_000,
        }.Select(value => new Choice<int>(FormatBitrate(value), value)).ToArray();
        Can1BitrateBox.ItemsSource = bitrates;
        Can2BitrateBox.ItemsSource = bitrates;
        Can1BitrateBox.DisplayMemberPath = nameof(Choice<int>.Label);
        Can2BitrateBox.DisplayMemberPath = nameof(Choice<int>.Label);
        Can1BitrateBox.SelectedValuePath = nameof(Choice<int>.Value);
        Can2BitrateBox.SelectedValuePath = nameof(Choice<int>.Value);
        Can1BitrateBox.SelectedValue = 500_000;
        Can2BitrateBox.SelectedValue = 500_000;

        var protocols = new[]
        {
            new Choice<CanProtocolType>("Classic CAN", CanProtocolType.ClassicCan),
        };
        var dataBitrates = new[]
        {
            100_000, 125_000, 250_000, 500_000, 800_000,
            1_000_000, 2_000_000, 4_000_000, 5_000_000,
        }.Select(value => new Choice<int>(FormatBitrate(value), value)).ToArray();
        foreach (var box in new[] { Can1ProtocolBox, Can2ProtocolBox })
        {
            box.ItemsSource = protocols;
            box.DisplayMemberPath = nameof(Choice<CanProtocolType>.Label);
            box.SelectedValuePath = nameof(Choice<CanProtocolType>.Value);
            box.SelectedValue = CanProtocolType.ClassicCan;
        }
        foreach (var box in new[] { Can1DataBitrateBox, Can2DataBitrateBox })
        {
            box.ItemsSource = dataBitrates;
            box.DisplayMemberPath = nameof(Choice<int>.Label);
            box.SelectedValuePath = nameof(Choice<int>.Value);
            box.SelectedValue = 2_000_000;
        }

        var modes = new[]
        {
            new Choice<CanChannelMode>(T("OnlineConsole.Choice.Normal", "正常"), CanChannelMode.Normal),
            new Choice<CanChannelMode>(T("OnlineConsole.Choice.ListenOnly", "只听"), CanChannelMode.ListenOnly),
            new Choice<CanChannelMode>(T("OnlineConsole.Choice.SelfReception", "自发自收"), CanChannelMode.SelfReception),
        };
        foreach (var box in new[] { Can1ModeBox, Can2ModeBox })
        {
            box.ItemsSource = modes;
            box.DisplayMemberPath = nameof(Choice<CanChannelMode>.Label);
            box.SelectedValuePath = nameof(Choice<CanChannelMode>.Value);
            box.SelectedValue = CanChannelMode.Normal;
        }

        var acceptanceModes = new[]
        {
            new Choice<CanAcceptanceFilterMode>(T("OnlineConsole.Choice.AllFrameFormats", "接收全部帧"), CanAcceptanceFilterMode.AllFrameFormats),
            new Choice<CanAcceptanceFilterMode>(T("OnlineConsole.Choice.StandardOnly", "仅标准帧"), CanAcceptanceFilterMode.StandardOnly),
            new Choice<CanAcceptanceFilterMode>(T("OnlineConsole.Choice.ExtendedOnly", "仅扩展帧"), CanAcceptanceFilterMode.ExtendedOnly),
        };
        foreach (var box in new[] { Can1AcceptanceModeBox, Can2AcceptanceModeBox })
        {
            box.ItemsSource = acceptanceModes;
            box.DisplayMemberPath = nameof(Choice<CanAcceptanceFilterMode>.Label);
            box.SelectedValuePath = nameof(Choice<CanAcceptanceFilterMode>.Value);
            box.SelectedValue = CanAcceptanceFilterMode.AllFrameFormats;
        }

        ChannelFilterBox.ItemsSource = new[]
        {
            new Choice<int>("CAN1", 0),
            new Choice<int>("CAN2", 1),
        };
        DirectionFilterBox.ItemsSource = new[]
        {
            new Choice<CanFrameDirection?>(T("OnlineConsole.Choice.All", "全部"), null),
            new Choice<CanFrameDirection?>("Rx", CanFrameDirection.Receive),
            new Choice<CanFrameDirection?>("Tx", CanFrameDirection.Transmit),
        };
        ConfigureChoiceBox(ChannelFilterBox);
        ChannelFilterBox.SelectedValue = _workspace.SelectedDisplayChannelIndex;
        ConfigureChoiceBox(DirectionFilterBox);

        SendChannelBox.ItemsSource = new[]
        {
            new Choice<int>("CAN1", 0),
            new Choice<int>("CAN2", 1),
        };
        SendFormatBox.ItemsSource = new[]
        {
            new Choice<CanFrameFormat>(T("OnlineConsole.Choice.StandardFrame", "标准帧"), CanFrameFormat.Standard),
            new Choice<CanFrameFormat>(T("OnlineConsole.Choice.ExtendedFrame", "扩展帧"), CanFrameFormat.Extended),
        };
        SendKindBox.ItemsSource = new[]
        {
            new Choice<CanFrameKind>(T("OnlineConsole.Choice.DataFrame", "数据帧"), CanFrameKind.Data),
            new Choice<CanFrameKind>(T("OnlineConsole.Choice.RemoteFrame", "远程帧"), CanFrameKind.Remote),
        };
        SendDlcBox.ItemsSource = Enumerable.Range(0, 9)
            .Select(value => new Choice<int>(value.ToString(CultureInfo.InvariantCulture), value))
            .ToArray();
        ConfigureChoiceBox(SendChannelBox);
        ConfigureChoiceBox(SendFormatBox);
        ConfigureChoiceBox(SendKindBox);
        ConfigureChoiceBox(SendDlcBox);
        SendDlcBox.SelectedValue = 8;

        PeriodicEndModeBox.ItemsSource = new[]
        {
            new Choice<PeriodicTransmitEndMode>(T("OnlineConsole.Choice.Continuous", "持续发送"), PeriodicTransmitEndMode.Continuous),
            new Choice<PeriodicTransmitEndMode>(T("OnlineConsole.Choice.FixedCount", "指定次数"), PeriodicTransmitEndMode.Count),
            new Choice<PeriodicTransmitEndMode>(T("OnlineConsole.Choice.FixedDuration", "指定时长"), PeriodicTransmitEndMode.Duration),
        };
        ConfigureChoiceBox(PeriodicEndModeBox);
        PopulateDbcMessages();
    }

    private static void ConfigureChoiceBox(ComboBox box)
    {
        box.DisplayMemberPath = "Label";
        box.SelectedValuePath = "Value";
        box.SelectedIndex = 0;
    }

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e) =>
        await RefreshDevicesAsync();

    private async Task RefreshDevicesAsync()
    {
        if (_busy || _workspace.ActiveSession is not null)
        {
            return;
        }

        await ExecuteBusyAsync(async () =>
        {
            try
            {
                var devices = await _workspace.EnumerateAsync();
                var enumerationErrors = _workspace.LastEnumerationErrors;
                DeviceComboBox.ItemsSource = devices;
                DeviceComboBox.SelectedIndex = devices.Count > 0 ? 0 : -1;
                ConsoleStatusText.Text = (devices.Count, enumerationErrors.Count) switch
                {
                    ( > 0, > 0) => F(
                        "OnlineConsole.Status.DevicesFoundWithErrorsFormat",
                        "发现 {0} 个 CAN 设备；另有 {1} 个适配器不可用（{2}）。",
                        devices.Count,
                        enumerationErrors.Count,
                        enumerationErrors[0].AdapterErrorCode),
                    ( > 0, _) => F(
                        "OnlineConsole.Status.DevicesFoundFormat",
                        "发现 {0} 个 CAN 设备。",
                        devices.Count),
                    (_, > 0) => F(
                        "OnlineConsole.Status.NoDevicesWithErrorsFormat",
                        "未发现可用 CAN 设备；有 {0} 个适配器不可用（{1}）。请检查对应驱动和运行库。",
                        enumerationErrors.Count,
                        enumerationErrors[0].AdapterErrorCode),
                    _ => T(
                        "OnlineConsole.Status.NoDevices",
                        "未发现受支持的 CAN 设备，请检查 USB 连接和驱动。"),
                };
            }
            catch (Exception exception)
            {
                DeviceComboBox.ItemsSource = Array.Empty<CanDeviceDescriptor>();
                ShowError(T("OnlineConsole.Title.RefreshFailed", "刷新设备失败"), exception.Message);
            }
        });
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceComboBox.SelectedItem is not CanDeviceDescriptor device)
        {
            ShowError(
                T("OnlineConsole.Title.Connect", "无法连接"),
                T("OnlineConsole.Prompt.SelectDeviceFirst", "请先选择设备。"));
            return;
        }

        await ExecuteBusyAsync(async () =>
        {
            var result = await _workspace.ConnectAsync(device);
            if (!result.Succeeded)
            {
                ShowOperationError(T("OnlineConsole.Title.ConnectFailed", "连接失败"), result.Error);
                return;
            }

            ConsoleStatusText.Text = F(
                "OnlineConsole.Status.ConnectedFormat",
                "已连接 {0}。请选择通道配置并启动。",
                device.DisplayName);
        });
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteBusyAsync(async () =>
        {
            var result = await _workspace.DisconnectAsync();
            if (!result.Succeeded)
            {
                ShowOperationError(T("OnlineConsole.Title.DisconnectFailed", "断开设备失败"), result.Error);
                return;
            }

            ConsoleStatusText.Text = T("OnlineConsole.Status.Disconnected", "设备已断开。");
        });
    }

    private async void StartRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace.ActiveSession is null) return;
        var dialog = new SaveFileDialog
        {
            Title = T("OnlineConsole.Recording.ChoosePath", "选择 ASC 记录位置"),
            Filter = "ASC (*.asc)|*.asc",
            DefaultExt = ".asc",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = $"CAN-{DateTime.Now:yyyyMMdd-HHmmss}.asc",
        };
        if (dialog.ShowDialog(HostWindow) != true) return;

        await ExecuteBusyAsync(async () =>
        {
            var result = await _workspace.StartRecordingAsync(
                _recordingPreferences.ToOptions(dialog.FileName));
            if (!result.Succeeded)
                ShowOperationError(T("OnlineConsole.Recording.StartFailed", "开始记录失败"), result.Error);
        });
    }

    internal string? RecordingDirectory => _workspace.RecordingSnapshot is { IsRecording: false } recording
        ? Path.GetDirectoryName(Path.GetFullPath(recording.CurrentPath)) : null;

    private void OpenRecordingFolder_Click(object sender, RoutedEventArgs e)
    {
        if (RecordingDirectory is not { } directory) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowError(T("OnlineConsole.Recording.OpenFolderFailed", "无法打开记录目录"), exception.Message);
        }
    }

    private async void StopRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace.RecordingSnapshot is not { OwnerKind: OnlineRecordingOwnerKind.Manual } recording) return;
        await ExecuteBusyAsync(async () =>
        {
            var result = await _workspace.StopRecordingAsync(recording.RecordingId);
            if (!result.Succeeded)
                ShowOperationError(T("OnlineConsole.Recording.StopFailed", "停止记录失败"), result.Error);
            else if (result.Snapshot is { IsComplete: false } stopped)
                ShowError(T("OnlineConsole.Recording.Incomplete", "ASC 记录不完整"),
                    stopped.Diagnostic ?? string.Empty);
        });
    }

    private void DeviceInfo_Click(object sender, RoutedEventArgs e)
    {
        var device = _workspace.ActiveSession?.Device ?? DeviceComboBox.SelectedItem as CanDeviceDescriptor;
        if (device is null)
        {
            return;
        }

        var dialog = new OnlineDeviceInfoWindow(BuildDeviceInfoPresentation(device));
        if (HostWindow is { } owner) dialog.Owner = owner;
        dialog.ShowDialog();
    }

    private void SupportedDevices_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SupportedCanDevicesWindow(_workspace.SupportedDeviceTypes)
        {
            Owner = HostWindow,
        };
        dialog.ShowDialog();
    }

    internal static OnlineDeviceInfoPresentation BuildDeviceInfoPresentation(CanDeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var version = device.VersionInfo;
        var periodic = device.Capabilities.SoftwarePeriodicTransmit;
        var periodicText = periodic is null
            ? T("OnlineConsole.DeviceInfo.PeriodicUnavailable", "不支持")
            : F(
                "OnlineConsole.DeviceInfo.PeriodicSoftwareFormat",
                "软件调度；周期 {0:0.###}..{1:0.###} ms；步进 {2:0.###} ms；最多 {3} 个任务；抖动 {4}",
                periodic.MinimumPeriod.TotalMilliseconds,
                periodic.MaximumPeriod.TotalMilliseconds,
                periodic.PeriodStep.TotalMilliseconds,
                periodic.MaximumConcurrentTasks,
                periodic.VerifiedMaximumJitter is { } jitter
                    ? F(
                        "OnlineConsole.DeviceInfo.JitterVerifiedFormat",
                        "已验证 ≤ {0:0.###} ms",
                        jitter.TotalMilliseconds)
                    : T(
                        "OnlineConsole.DeviceInfo.JitterUnverified",
                        "尚未完成受控总线实物验证"));
        var timestampCapability = device.Capabilities.DeviceTimestamp;
        var timestampText = timestampCapability.ReceiveTimestampAvailable
            ? F(
                "OnlineConsole.DeviceInfo.TimestampFormat",
                "设备相对时间；分辨率 {0} ms；{1}",
                (timestampCapability.SecondsPerTick * 1000).ToString(
                    "0.#########",
                    CultureInfo.CurrentCulture),
                timestampCapability.Scope switch
                {
                    CanDeviceTimestampScope.Device =>
                        T("OnlineConsole.DeviceInfo.TimestampScope.Device", "整机共享计数器"),
                    CanDeviceTimestampScope.Channel =>
                        T("OnlineConsole.DeviceInfo.TimestampScope.Channel", "每通道独立计数器"),
                    _ => T(
                        "OnlineConsole.DeviceInfo.TimestampScope.Unknown",
                        "计数器作用域未验证，按通道隔离"),
                })
            : T("OnlineConsole.DeviceInfo.TimestampUnavailable", "设备时间戳不可用");

        var diagnostic = string.IsNullOrWhiteSpace(version?.AdapterDiagnostic) ? "--" : version.AdapterDiagnostic;
        var protocols = device.Capabilities.Protocols.HasFlag(CanProtocolCapabilities.CanFd)
            ? "Classic CAN / CAN FD"
            : "Classic CAN";
        return new(
            device.DisplayName,
            device.DeviceInstanceId,
            device.AdapterType,
            device.Capabilities.ChannelCount.ToString(CultureInfo.CurrentCulture),
            version?.HardwareType ?? "--",
            version?.SerialNumber ?? "--",
            version?.HardwareVersion ?? "--",
            version?.FirmwareVersion ?? "--",
            version?.DriverVersion ?? "--",
            version?.InterfaceLibraryVersion ?? "--",
            protocols,
            timestampText,
            periodicText,
            diagnostic,
            [
                new(T("OnlineConsole.DeviceInfo.Device", "设备"), device.DisplayName),
                new(T("OnlineConsole.DeviceInfo.Instance", "实例"), device.DeviceInstanceId),
                new(T("OnlineConsole.DeviceInfo.Adapter", "适配器"), device.AdapterType),
                new(T("OnlineConsole.DeviceInfo.Channels", "通道数"), device.Capabilities.ChannelCount.ToString(CultureInfo.CurrentCulture)),
                new(T("OnlineConsole.DeviceInfo.Protocol", "协议"), protocols)
            ],
            [
                new(T("OnlineConsole.DeviceInfo.HardwareType", "硬件类型"), version?.HardwareType ?? "--"),
                new(T("OnlineConsole.DeviceInfo.SerialNumber", "序列号"), version?.SerialNumber ?? "--"),
                new(T("OnlineConsole.DeviceInfo.HardwareVersion", "硬件版本"), version?.HardwareVersion ?? "--"),
                new(T("OnlineConsole.DeviceInfo.FirmwareVersion", "固件版本"), version?.FirmwareVersion ?? "--"),
                new(T("OnlineConsole.DeviceInfo.DriverVersion", "驱动版本"), version?.DriverVersion ?? "--"),
                new(T("OnlineConsole.DeviceInfo.LibraryVersion", "接口库版本"), version?.InterfaceLibraryVersion ?? "--")
            ],
            [
                new(T("OnlineConsole.DeviceInfo.PrimaryTime", "主时间源"), timestampText),
                new(T("OnlineConsole.DeviceInfo.PeriodicTransmit", "周期发送能力"), periodicText),
                new(T("OnlineConsole.DeviceInfo.Termination", "终端电阻"),
                    device.Capabilities.SupportsTermination
                        ? T("OnlineConsole.DeviceInfo.TerminationAvailable", "支持每通道控制")
                        : T("OnlineConsole.DeviceInfo.TerminationUnavailable", "不支持软件控制")),
                new(T("OnlineConsole.DeviceInfo.AdapterDiagnostic", "适配器诊断"), diagnostic)
            ]);
    }

    internal static string BuildDeviceInfoText(CanDeviceDescriptor device)
    {
        var info = BuildDeviceInfoPresentation(device);
        return F(
            "OnlineConsole.DeviceInfo.Format",
            "设备：{0}\n实例：{1}\n适配器：{2}\n通道：{3}\n硬件类型：{4}\n序列号：{5}\n硬件版本：{6}\n固件版本：{7}\n驱动版本：{8}\n接口库版本：{9}\n协议：{10}\n主时间源：{11}\n周期发送能力：{12}\nAdapter 诊断：{13}",
            info.Device,
            info.Instance,
            info.Adapter,
            info.Channels,
            info.HardwareType,
            info.SerialNumber,
            info.HardwareVersion,
            info.FirmwareVersion,
            info.DriverVersion,
            info.InterfaceLibraryVersion,
            info.Protocol,
            info.PrimaryTimeSource,
            info.PeriodicTransmit,
            info.AdapterDiagnostic);
    }

    private async void StartChannel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string channelText } ||
            !int.TryParse(channelText, out var channelIndex))
        {
            return;
        }

        var configuration = BuildChannelConfiguration(channelIndex);
        await ExecuteBusyAsync(async () =>
        {
            var result = await _workspace.ConfigureAndStartChannelAsync(configuration);
            if (!result.Succeeded)
            {
                ShowOperationError(
                    F("OnlineConsole.Title.ChannelStartFailedFormat", "CAN{0} 启动失败", channelIndex + 1),
                    result.Error);
                return;
            }

            ConsoleStatusText.Text = F(
                "OnlineConsole.Status.ChannelStartedFormat",
                "CAN{0} 已启动，发送能力由通道模式决定。",
                channelIndex + 1);
        });
    }

    private async void StopChannel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string channelText } ||
            !int.TryParse(channelText, out var channelIndex))
        {
            return;
        }

        await ExecuteBusyAsync(async () =>
        {
            var result = await _workspace.StopChannelAsync(channelIndex);
            if (!result.Succeeded)
            {
                ShowOperationError(
                    F("OnlineConsole.Title.ChannelStopFailedFormat", "CAN{0} 停止失败", channelIndex + 1),
                    result.Error);
                return;
            }

            ConsoleStatusText.Text = F(
                "OnlineConsole.Status.ChannelStoppedFormat",
                "CAN{0} 已停止，禁止发送。",
                channelIndex + 1);
        });
    }

    private void UnlockChannel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string channelText } ||
            !int.TryParse(channelText, out var channelIndex) ||
            _workspace.ActiveSession?.GetSnapshot().Channels[channelIndex] is not { } channel)
        {
            return;
        }

        if (channel.IsTransmitUnlocked)
        {
            _workspace.LockChannel(channelIndex);
            ConsoleStatusText.Text = F(
                "OnlineConsole.Status.ChannelLockedFormat",
                "CAN{0} 发送已锁定。",
                channelIndex + 1);
            return;
        }

        var configuration = channel.Configuration;
        var answer = MessageBox.Show(
            HostWindow,
            F(
                "OnlineConsole.ConfirmUnlock.Format",
                "设备：{0}\n通道：CAN{1}\n波特率：{2}\n模式：{3}\n\n解锁后，单帧和周期发送可向 CAN 总线提交数据。",
                _workspace.ActiveSession.Device.DisplayName,
                channelIndex + 1,
                FormatBitrate(configuration?.ArbitrationBitrate ?? 0),
                FormatMode(configuration?.Mode)),
            T("OnlineConsole.Title.ConfirmUnlock", "确认解锁发送"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        var result = _workspace.UnlockChannel(channelIndex);
        if (!result.Succeeded)
        {
            ShowOperationError(T("OnlineConsole.Title.UnlockFailed", "无法解锁发送"), result.Error);
        }
    }

    private async void SendOnce_Click(object sender, RoutedEventArgs e)
    {
        if (_sendOncePending)
        {
            return;
        }

        if (!TryCreateSendRequest(out var request, out var error))
        {
            ShowError(T("OnlineConsole.Title.InvalidFrame", "发送帧无效"), error);
            return;
        }

        _sendOncePending = true;
        UpdateTransmitCommandAvailability();
        try
        {
            var result = await _workspace.SendOnceAsync(request!);
            if (!result.Succeeded)
            {
                ShowOperationError(T("OnlineConsole.Title.SendFailed", "发送失败"), result.Error);
                return;
            }

            ConsoleStatusText.Text = T(
                "OnlineConsole.Status.SendOnceSucceeded",
                "单帧已由设备确认提交。");
        }
        catch (OperationCanceledException)
        {
            ConsoleStatusText.Text = T("OnlineConsole.Status.Canceled", "操作已取消。");
        }
        catch (Exception exception)
        {
            ShowError(T("OnlineConsole.Title.SendFailed", "发送失败"), exception.Message);
        }
        finally
        {
            _sendOncePending = false;
            UpdateTransmitCommandAvailability();
        }
    }

    private void StartPeriodic_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCreateSendRequest(out var request, out var frameError))
        {
            ShowError(T("OnlineConsole.Title.InvalidPeriodic", "周期任务无效"), frameError);
            return;
        }

        if (!double.TryParse(
                PeriodMillisecondsTextBox.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out var periodMilliseconds) ||
            !double.IsFinite(periodMilliseconds) ||
            periodMilliseconds <= 0 ||
            !TryCreateTimeSpanFromMilliseconds(
                periodMilliseconds,
                allowZero: false,
                out var period))
        {
            ShowError(
                T("OnlineConsole.Title.InvalidPeriodic", "周期任务无效"),
                T("OnlineConsole.Validation.Period", "周期必须是大于 0 的有效数值。"));
            return;
        }

        var definition = PeriodicTransmitDefinition.Continuous(
            $"{FormatCanId(request!.Frame.Id, request.Frame.Format)} / {periodMilliseconds:0.###} ms",
            request,
            period);
        var result = _workspace.StartPeriodic(definition);
        if (!result.Succeeded)
        {
            ShowOperationError(T("OnlineConsole.Title.StartPeriodicFailed", "无法启动周期任务"), result.Error);
            return;
        }

        _simplePeriodicDefinitionId = definition.Id;
        ConsoleStatusText.Text = T(
            "OnlineConsole.Status.PeriodicStarted",
            "软件周期发送任务已启动。");
        RefreshState();
    }

    private async void StopSelectedPeriodic_Click(object sender, RoutedEventArgs e)
    {
        var definitionId =
            (TransmitRunsGrid.SelectedItem as TransmitRunRow) is { IsRunning: true } selected
                ? selected.DefinitionId
                : _simplePeriodicDefinitionId;

        if (definitionId is { } id)
        {
            await _workspace.StopPeriodicAsync(id);
            RefreshState();
        }
    }

    private void ReleaseSelectedCompletedTransmitRun_Click(object sender, RoutedEventArgs e)
    {
        if (TransmitRunsGrid.SelectedItem is not TransmitRunRow { IsRunning: false } run)
        {
            return;
        }

        var result = _workspace.ReleaseCompletedTransmitRun(run.DefinitionId);
        if (!result.Succeeded)
        {
            ShowOperationError(
                T("OnlineConsole.Title.ReleaseCompletedRunFailed", "无法删除发送运行"),
                result.Error);
            return;
        }

        ConsoleStatusText.Text = T(
            "OnlineConsole.Status.CompletedRunReleased",
            "已删除选中的发送运行及其审计文件。");
        RefreshState();
    }

    private void ClearCompletedTransmitRuns_Click(object sender, RoutedEventArgs e)
    {
        var released = _workspace.ReleaseCompletedTransmitRuns();
        ConsoleStatusText.Text = F(
            "OnlineConsole.Status.CompletedRunsClearedFormat",
            "已清理 {0} 条完成的发送运行及其审计文件。",
            released);
        RefreshState();
    }

    private void TransmitRunsGrid_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) => UpdateTransmitRunActions();

    private void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        var nowTicks = Environment.TickCount64;
        foreach (var row in _aggregateFrames) row.ClearExpiredHighlights(nowTicks);
        var page = _displayPump?.Latest;
        if (page is not null && page.QueryRevision == _queryRevision && !ReferenceEquals(page, _displayPage))
        {
            ApplyDisplayPage(page, nowTicks);
            _displayPage = page;
        }
        if (_displayPump?.Failure is { } failure)
        {
            ConsoleStatusText.Text = failure.Message;
        }
        var stateDirty = Interlocked.Exchange(ref _stateDirty, 0) != 0;
        if (nowTicks >= _nextStateRefreshAt || stateDirty)
        {
            RefreshState();
            _nextStateRefreshAt = nowTicks + StateRefreshIntervalMilliseconds;
        }
    }

    private void ApplyDisplayPage(OnlineDisplayPage page, long now)
    {
        _updatingDisplay = true;
        try
        {
            HistoryStatusText.Text = page.OldestRetainedFrame is { } oldest
                ? F("OnlineConsole.History.Status",
                    "Retained {0:N0} / {1:N0} rows; oldest sequence {2}, device time {3}",
                    page.RetainedCount, page.Capacity, oldest.SessionSequence,
                    oldest.DeviceRelativeTimeSeconds is { } seconds
                        ? $"{seconds.ToString("0.#########", CultureInfo.InvariantCulture)} s ({oldest.DeviceTimeDomainId}, e{oldest.DeviceTimeEpoch})"
                        : T("OnlineConsole.History.NoTime", "no valid device time"))
                : F("OnlineConsole.History.Empty",
                    "Retained 0 / {0:N0} rows; no history available", page.Capacity);
            var aggregate = AggregateFrameGrid.Visibility == Visibility.Visible;
            DisplayHistoryScrollBar.Maximum = Math.Max(0, page.TotalCount - (_displayQuery?.PageSize ?? 40));
            DisplayHistoryScrollBar.ViewportSize = _displayQuery?.PageSize ?? 40;
            DisplayHistoryScrollBar.LargeChange = _displayQuery?.PageSize ?? 40;
            DisplayHistoryScrollBar.Value = page.Offset;
            if (aggregate)
            {
                while (_aggregateFrames.Count > page.Aggregates.Length)
                    _aggregateFrames.RemoveAt(_aggregateFrames.Count - 1);
                for (var i = 0; i < page.Aggregates.Length; i++)
                {
                    var snapshot = page.Aggregates[i];
                    if (i == _aggregateFrames.Count)
                        _aggregateFrames.Add(OnlineAggregateFrameRow.From(snapshot.Frame));
                    else if (_aggregateFrames[i].Key != OnlineAggregateKey.From(snapshot.Frame))
                        _aggregateFrames[i] = OnlineAggregateFrameRow.From(snapshot.Frame);
                    _aggregateFrames[i].ApplySnapshot(snapshot, now);
                }
            }
            else
            {
                while (_frames.Count > page.Frames.Length) _frames.RemoveAt(_frames.Count - 1);
                for (var i = 0; i < page.Frames.Length; i++)
                {
                    if (i == _frames.Count) _frames.Add(OnlineFrameRow.From(page.Frames[i]));
                    else
                    {
                        if (!_frames[i].Matches(page.Frames[i]) && FrameGrid.SelectedItem == _frames[i])
                            FrameGrid.SelectedItem = null;
                        _frames[i].Apply(page.Frames[i]);
                    }
                }
                if (PauseAutoScrollCheckBox.IsChecked == true && page.Frames.Length > 0)
                    _displayAnchor = page.Frames[0].SessionSequence;
            }
        }
        finally { _updatingDisplay = false; }
        SubmitDisplayQuery();
    }

    private void RefreshState()
    {
        if (ChannelFilterBox.SelectedValue is not int displayedChannel ||
            displayedChannel != _workspace.SelectedDisplayChannelIndex)
        {
            ChannelFilterBox.SelectedValue = _workspace.SelectedDisplayChannelIndex;
        }
        SyncDisplaySource();
        var session = _workspace.ActiveSession;
        var snapshot = session?.GetSnapshot();
        var connected = session is not null;
        ApplyDeviceCapabilities(session?.Device);
        if (session is not null && !Equals(DeviceComboBox.SelectedItem, session.Device))
        {
            DeviceComboBox.ItemsSource = new[] { session.Device };
            DeviceComboBox.SelectedItem = session.Device;
            ConsoleStatusText.Text = $"已连接 {session.Device.DisplayName}，正在显示当前会话。";
        }
        RefreshDevicesButton.IsEnabled = !_busy && !connected;
        DeviceComboBox.IsEnabled = !_busy && !connected;
        ConnectButton.IsEnabled = !_busy && !connected && DeviceComboBox.SelectedItem is not null;
        DisconnectButton.IsEnabled = !_busy && connected;
        var recording = _workspace.RecordingSnapshot;
        StartRecordingButton.IsEnabled = !_busy && connected &&
            snapshot!.DeviceState == CanDeviceSessionState.Open && recording?.IsRecording != true;
        StopRecordingButton.IsEnabled = !_busy && recording is
            { IsRecording: true, OwnerKind: OnlineRecordingOwnerKind.Manual };
        ConsoleSettingsButton.IsEnabled = !_busy;
        OpenRecordingFolderButton.IsEnabled = recording is { IsRecording: false };
        RecordingPathText.Text = recording?.CurrentPath ?? string.Empty;
        RecordingPathText.Visibility = recording is null ? Visibility.Collapsed : Visibility.Visible;
        RecordingStatusText.Text = recording is null
            ? T("OnlineConsole.Recording.NotStarted", "ASC 记录：未开始")
            : F("OnlineConsole.Recording.StatusFormat",
                "ASC 记录：{0} | 第 {1} 卷 | {2:N0} 帧 | {3} | {4} | ASC {5:N0} B | {6}",
                recording.IsRecording
                    ? T("OnlineConsole.Recording.Running", "记录中")
                    : T("OnlineConsole.Recording.Stopped", "已停止"),
                recording.PartIndex, recording.FrameCount,
                recording.IsComplete
                    ? recording.IsRecording
                        ? T("OnlineConsole.Recording.NoLossDetected", "暂未发现缺失")
                        : T("OnlineConsole.Recording.Complete", "完整")
                    : T("OnlineConsole.Recording.Incomplete", "不完整"),
                recording.Duration.ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture),
                recording.CurrentFileBytes, recording.RecordingId.ToString("N"));
        if (recording is not null)
        {
            RecordingStatusText.Text = (recording.OwnerKind == OnlineRecordingOwnerKind.Manual
                ? T("OnlineConsole.Recording.ManualOwner", "人工记录")
                : T("OnlineConsole.Recording.TestOwner", "测试自动记录")) + " | " + RecordingStatusText.Text;
        }
        RecordingQueueText.Visibility = recording is null ? Visibility.Collapsed : Visibility.Visible;
        RecordingQueueText.Text = recording is null ? string.Empty :
            F("OnlineConsole.Recording.Queue", "待写 {0:N0} / {1:N0} 帧",
                recording.PendingFrameCount, recording.QueueCapacity) +
            (recording.IsBacklogged ? " | " + T("OnlineConsole.Recording.Backlog", "记录积压") : string.Empty);
        RecordingQueueText.ToolTip = recording is null ? null :
            F("OnlineConsole.Recording.QueueHint", "积压阈值 {0:N0} 帧；恢复阈值 {1:N0} 帧；采样峰值 {2:N0} 帧。",
                recording.BacklogWarningThreshold, recording.BacklogRecoveryThreshold, recording.PeakPendingFrameCount);
        var integrityAlert = _workspace.IntegrityAlert;
        AcknowledgeIntegrityAlertButton.Tag = integrityAlert.Revision;
        AcknowledgeIntegrityAlertButton.Visibility = integrityAlert.RequiresAcknowledgement
            ? Visibility.Visible : Visibility.Collapsed;
        RecordingStatusText.ToolTip = recording is null
            ? null : $"{RecordingStatusText.Text}{Environment.NewLine}{recording.CurrentPath}{Environment.NewLine}" +
                F("OnlineConsole.Recording.MetadataSize", "元数据：{0:N0} B", recording.CurrentMetadataBytes) + Environment.NewLine +
                T("OnlineConsole.Recording.KeepMetadata",
                    "无损回读需同时保留同名 .asc.meta.jsonl 文件。") +
                (recording.OwnerTestRunId is { } testRunId ? Environment.NewLine +
                    F("OnlineConsole.Recording.TestRunId", "测试运行 ID：{0}", testRunId.ToString("N")) : string.Empty) +
                (recording.Diagnostic is null ? string.Empty :
                    Environment.NewLine + recording.Diagnostic);
        RecordingStatusText.Foreground = new SolidColorBrush(recording is { IsComplete: false } or { IsBacklogged: true }
            ? integrityAlert.RequiresAcknowledgement ? Color.FromRgb(185, 28, 28) : Color.FromRgb(146, 64, 14)
            : Color.FromRgb(71, 85, 105));
        RecordingQueueText.Foreground = RecordingStatusText.Foreground;
        DeviceInfoButton.IsEnabled = connected;
        AdvancedFilterButton.IsEnabled = connected && !_busy &&
            snapshot!.Channels.All(channel => channel.State != CanChannelState.Running);

        if (!connected)
        {
            DeviceStateText.Text = T("OnlineConsole.State.Disconnected", "未连接");
            DeviceStateBadge.Background = new SolidColorBrush(Color.FromRgb(226, 232, 240));
            DeviceStateBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225));
            UpdateChannelControls(0, null, false);
            UpdateChannelControls(1, null, false);
            TotalStatisticsText.Text = "Rx 0 / Tx 0";
            SetIntegrity(T("OnlineConsole.Integrity.Disconnected", "数据完整性：未连接"), false);
            ApplyIntegrityAlert(integrityAlert);
            RefreshTransmitRuns();
            return;
        }

        var faulted = snapshot!.DeviceState == CanDeviceSessionState.Faulted;
        DeviceStateText.Text = faulted
            ? T("OnlineConsole.State.Faulted", "设备故障")
            : T("OnlineConsole.State.Connected", "已连接");
        DeviceStateBadge.Background = new SolidColorBrush(
            faulted ? Color.FromRgb(254, 226, 226) : Color.FromRgb(220, 252, 231));
        DeviceStateBadge.BorderBrush = new SolidColorBrush(
            faulted ? Color.FromRgb(239, 68, 68) : Color.FromRgb(34, 197, 94));
        foreach (var channel in snapshot.Channels)
        {
            UpdateChannelControls(channel.ChannelIndex, channel, snapshot.DeviceState == CanDeviceSessionState.Open);
        }

        TotalStatisticsText.Text =
            $"Rx {snapshot.TotalReceivedFrames:N0} / Tx {snapshot.TotalTransmittedFrames:N0}";
        SetIntegrity(
            snapshot.Integrity == CanSessionIntegrity.Complete
                ? T("OnlineConsole.Integrity.Complete", "数据完整性：完整")
                : snapshot.Integrity == CanSessionIntegrity.TimeContinuityLost
                    ? T("OnlineConsole.Integrity.TimeContinuityLost", "数据完整性：时间连续性丢失")
                    : T("OnlineConsole.Integrity.Incomplete", "数据完整性：不完整"),
            snapshot.Integrity == CanSessionIntegrity.Complete);
        ApplyIntegrityAlert(integrityAlert);
        DiagnosticTextBox.Text = string.Join(
            Environment.NewLine,
            snapshot.Diagnostics.TakeLast(20).Select(item =>
                $"{item.ObservedAt:HH:mm:ss.fff}  {item.Code}  {item.DiagnosticMessage}"));
        RefreshTransmitRuns();
    }

    private void UpdateChannelControls(int channelIndex, CanChannelStatusSnapshot? channel, bool deviceOpen)
    {
        var bitrate = channelIndex == 0 ? Can1BitrateBox : Can2BitrateBox;
        var mode = channelIndex == 0 ? Can1ModeBox : Can2ModeBox;
        var start = channelIndex == 0 ? StartCan1Button : StartCan2Button;
        var stop = channelIndex == 0 ? StopCan1Button : StopCan2Button;
        var unlock = channelIndex == 0 ? UnlockCan1Button : UnlockCan2Button;
        var rate = channelIndex == 0 ? Can1RateText : Can2RateText;
        var count = channelIndex == 0 ? Can1CountText : Can2CountText;
        var pending = channelIndex == 0 ? Can1PendingText : Can2PendingText;
        var status = channelIndex == 0 ? Can1StatusText : Can2StatusText;
        var running = channel?.State == CanChannelState.Running;
        var connected = deviceOpen && channel is not null;

        bitrate.IsEnabled = connected && !running && !_busy;
        mode.IsEnabled = connected && !running && !_busy;
        start.IsEnabled = connected && !running && !_busy;
        stop.IsEnabled = connected && running && !_busy;
        unlock.IsEnabled = connected && running &&
            channel!.Configuration?.Mode == CanChannelMode.Normal && !_busy;
        unlock.Content = channel?.IsTransmitUnlocked == true
            ? T("OnlineConsole.Action.LockSending", "锁定发送")
            : T("OnlineConsole.Action.UnlockSending", "解锁发送");
        rate.Text = F(
            "OnlineConsole.Rate.Format",
            "{0:N0} 帧/s",
            channel?.ReceiveFramesPerSecond ?? 0);
        count.Text = $"{channel?.TotalReceivedFrames ?? 0:N0} / {channel?.TotalTransmittedFrames ?? 0:N0}";
        pending.Text = channel?.DevicePendingFrames?.ToString("N0", CultureInfo.CurrentCulture) ?? "--";
        var sending = channel is { State: CanChannelState.Running, IsTransmitUnlocked: true }
            ? T("OnlineConsole.Channel.SendAvailable", "可发送")
            : channel?.Configuration?.Mode == CanChannelMode.ListenOnly
                ? T("OnlineConsole.Channel.ReceiveOnly", "仅接收")
                : T("OnlineConsole.Channel.SendUnavailable", "不可发送");
        status.Text = channel is null ? FormatState(CanChannelState.Unconfigured)
            : $"{FormatState(channel.State)} / {sending}";
        var summary = channelIndex == 0 ? Can1SummaryText : Can2SummaryText;
        summary.Text = $"CAN{channelIndex + 1}  {status.Text}  |  {rate.Text}  |  Rx/Tx {count.Text}";
        summary.ToolTip = $"{summary.Text}  |  {FormatBitrate(channel?.Configuration?.ArbitrationBitrate ?? 0)}  |  " +
            $"{FormatMode(channel?.Configuration?.Mode)}  |  {T("OnlineConsole.Column.DevicePending", "设备待接收")} {pending.Text}";
        _openSettingsDialog?.RefreshChannelCommands();
    }

    private void RefreshTransmitRuns()
    {
        var selectedDefinitionId =
            (TransmitRunsGrid.SelectedItem as TransmitRunRow)?.DefinitionId;
        var snapshots = _workspace.GetTransmitRuns();
        var rows = snapshots.Select(TransmitRunRow.From).ToArray();
        while (_transmitRuns.Count > rows.Length) _transmitRuns.RemoveAt(_transmitRuns.Count - 1);
        for (var i = 0; i < rows.Length; i++)
        {
            if (i == _transmitRuns.Count) _transmitRuns.Add(rows[i]);
            else if (_transmitRuns[i] != rows[i]) _transmitRuns[i] = rows[i];
        }

        if (selectedDefinitionId is { } definitionId)
        {
            TransmitRunsGrid.SelectedItem = _transmitRuns.FirstOrDefault(
                run => run.DefinitionId == definitionId);
        }

        UpdateTransmitRunActions();
        UpdateTransmitCommandAvailability();
        RefreshTransmitListRunStates(_transmitRuns);
    }

    private void UpdateTransmitCommandAvailability()
    {
        var selectedChannel = SendChannelBox.SelectedValue as int? ?? 0;
        var channel = _workspace.ActiveSession?.GetSnapshot().Channels
            .FirstOrDefault(item => item.ChannelIndex == selectedChannel);
        var reserved = _workspace.IsInjectionChannelReserved(selectedChannel);
        var canSend = channel?.State == CanChannelState.Running && channel.IsTransmitUnlocked && !reserved;
        var periodicCapability = _workspace.ActiveSession?.Device.Capabilities
            .SoftwarePeriodicTransmit;
        SendOnceButton.IsEnabled = canSend && !_busy && !_sendOncePending;
        SendOnceButton.ToolTip = reserved ? "当前通道由注入测试独占，测试结束后可手动发送。" : null;
        var simpleRunIsActive = _simplePeriodicDefinitionId is { } definitionId &&
            _transmitRuns.Any(run => run.DefinitionId == definitionId && run.IsRunning);
        StartPeriodicButton.IsEnabled = canSend &&
            !_busy &&
            !simpleRunIsActive &&
            periodicCapability is not null;
        StartPeriodicButton.ToolTip = periodicCapability is null
            ? T(
                "OnlineConsole.Tooltip.PeriodicUnavailable",
                "当前设备不支持周期发送。")
            : null;
        UpdateTransmitListCommandAvailability();
    }

    private void UpdateTransmitRunActions()
    {
        var selected = TransmitRunsGrid.SelectedItem as TransmitRunRow;
        var simpleRun = _simplePeriodicDefinitionId is { } definitionId
            ? _transmitRuns.FirstOrDefault(run => run.DefinitionId == definitionId)
            : null;
        StopSelectedPeriodicButton.IsEnabled = simpleRun?.IsRunning == true || selected?.IsRunning == true;
        StopRunFromTaskPageButton.IsEnabled = selected?.IsRunning == true;
        PeriodicStatusText.Text = simpleRun switch
        {
            { IsRunning: true } => F(
                "OnlineConsole.Status.PeriodicRunningFormat",
                "正在周期发送：{0}，已成功 {1:N0} 帧。",
                simpleRun.PeriodText,
                simpleRun.SuccessfulCount),
            not null => F(
                "OnlineConsole.Status.PeriodicStoppedFormat",
                "周期发送已停止：{0}，成功 {1:N0} 帧。",
                simpleRun.StateText,
                simpleRun.SuccessfulCount),
            _ => T("OnlineConsole.Status.PeriodicIdle", "周期发送未启动。"),
        };
        ReleaseSelectedCompletedTransmitRunButton.IsEnabled =
            selected is { IsRunning: false };
        ClearCompletedTransmitRunsButton.IsEnabled =
            _transmitRuns.Any(run => !run.IsRunning);
    }

    private void ApplyDeviceCapabilities(CanDeviceDescriptor? device)
    {
        var deviceId = device?.DeviceInstanceId;
        if (StringComparer.Ordinal.Equals(_appliedCapabilityDeviceId, deviceId)) return;
        _appliedCapabilityDeviceId = deviceId;

        var capabilities = device?.Capabilities;
        var protocolValues = capabilities?.Protocols.HasFlag(CanProtocolCapabilities.CanFd) == true
            ? new[] { CanProtocolType.ClassicCan, CanProtocolType.CanFd }
            : new[] { CanProtocolType.ClassicCan };
        var arbitrationValues = capabilities?.Bitrates.ArbitrationBitrates.Count > 0
            ? capabilities.Bitrates.ArbitrationBitrates.OrderBy(value => value).ToArray()
            : new[] { 500_000 };
        var dataValues = capabilities?.Bitrates.DataBitrates.Count > 0
            ? capabilities.Bitrates.DataBitrates.OrderBy(value => value).ToArray()
            : new[] { 2_000_000 };
        var modeValues = capabilities?.ChannelModes.Count > 0
            ? capabilities.ChannelModes.OrderBy(value => value).ToArray()
            : new[] { CanChannelMode.Normal };

        foreach (var box in new[] { Can1ProtocolBox, Can2ProtocolBox })
        {
            box.ItemsSource = protocolValues.Select(value => new Choice<CanProtocolType>(
                value == CanProtocolType.CanFd ? "CAN FD" : "Classic CAN", value)).ToArray();
            box.SelectedValue = CanProtocolType.ClassicCan;
        }
        foreach (var box in new[] { Can1BitrateBox, Can2BitrateBox })
        {
            box.ItemsSource = arbitrationValues.Select(value => new Choice<int>(FormatBitrate(value), value)).ToArray();
            box.SelectedValue = arbitrationValues.Contains(500_000) ? 500_000 : arbitrationValues[0];
        }
        foreach (var box in new[] { Can1DataBitrateBox, Can2DataBitrateBox })
        {
            box.ItemsSource = dataValues.Select(value => new Choice<int>(FormatBitrate(value), value)).ToArray();
            box.SelectedValue = dataValues.Contains(2_000_000) ? 2_000_000 : dataValues[0];
        }
        foreach (var box in new[] { Can1ModeBox, Can2ModeBox })
        {
            box.ItemsSource = modeValues.Select(value => new Choice<CanChannelMode>(FormatMode(value), value)).ToArray();
            box.SelectedValue = modeValues.Contains(CanChannelMode.Normal)
                ? CanChannelMode.Normal
                : modeValues[0];
        }

        var termination = capabilities?.SupportsTermination == true ? true : (bool?)null;
        Can1TerminationCheckBox.IsChecked = termination;
        Can2TerminationCheckBox.IsChecked = termination;
    }

    private CanChannelConfiguration BuildChannelConfiguration(int channelIndex)
    {
        var protocol = channelIndex == 0 ? Can1ProtocolBox : Can2ProtocolBox;
        var bitrate = channelIndex == 0 ? Can1BitrateBox : Can2BitrateBox;
        var dataBitrate = channelIndex == 0 ? Can1DataBitrateBox : Can2DataBitrateBox;
        var mode = channelIndex == 0 ? Can1ModeBox : Can2ModeBox;
        var termination = channelIndex == 0 ? Can1TerminationCheckBox : Can2TerminationCheckBox;
        var selectedProtocol = protocol.SelectedValue is CanProtocolType value
            ? value
            : CanProtocolType.ClassicCan;
        return new CanChannelConfiguration(
            channelIndex,
            selectedProtocol,
            (int)bitrate.SelectedValue,
            selectedProtocol == CanProtocolType.CanFd ? (int?)dataBitrate.SelectedValue : null,
            (CanChannelMode)mode.SelectedValue,
            channelIndex == 0 ? _can1AcceptanceFilter : _can2AcceptanceFilter,
            termination.IsChecked);
    }

    private void AdvancedFilter_Click(object sender, RoutedEventArgs e) =>
        AdvancedFilterPopup.IsOpen = true;

    private void ResetAdvancedFilter_Click(object sender, RoutedEventArgs e)
    {
        Can1AcceptanceCodeBox.Text = "0x00000000";
        Can1AcceptanceMaskBox.Text = "0xFFFFFFFF";
        Can1AcceptanceModeBox.SelectedValue = CanAcceptanceFilterMode.AllFrameFormats;
        Can2AcceptanceCodeBox.Text = "0x00000000";
        Can2AcceptanceMaskBox.Text = "0xFFFFFFFF";
        Can2AcceptanceModeBox.SelectedValue = CanAcceptanceFilterMode.AllFrameFormats;
    }

    private void ApplyAdvancedFilter_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadAcceptanceFilter(
                Can1AcceptanceCodeBox,
                Can1AcceptanceMaskBox,
                Can1AcceptanceModeBox,
                out var can1) ||
            !TryReadAcceptanceFilter(
                Can2AcceptanceCodeBox,
                Can2AcceptanceMaskBox,
                Can2AcceptanceModeBox,
                out var can2))
        {
            ShowError(
                T("OnlineConsole.Title.InvalidFilter", "验收滤波设置无效"),
                T("OnlineConsole.Validation.FilterHex", "验收码和屏蔽码必须是 0x00000000 到 0xFFFFFFFF 的十六进制数。"));
            return;
        }

        _can1AcceptanceFilter = can1!;
        _can2AcceptanceFilter = can2!;
        AdvancedFilterPopup.IsOpen = false;
        ConsoleStatusText.Text = T(
            "OnlineConsole.Status.FilterSaved",
            "验收滤波设置已保存，将在下次启动通道时应用。");
    }

    private static bool TryReadAcceptanceFilter(
        TextBox codeBox,
        TextBox maskBox,
        ComboBox modeBox,
        out CanAcceptanceFilter? filter)
    {
        filter = null;
        if (!TryParseUInt32Hex(codeBox.Text, out var code) ||
            !TryParseUInt32Hex(maskBox.Text, out var mask) ||
            modeBox.SelectedValue is not CanAcceptanceFilterMode mode)
        {
            return false;
        }

        filter = new CanAcceptanceFilter(code, mask, mode);
        return true;
    }

    private static bool TryParseUInt32Hex(string text, out uint value)
    {
        value = 0;
        var token = text.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            token = token[2..];
        }

        return token.Length is > 0 and <= 8 &&
            uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private bool TryCreateSendRequest(out CanSendRequest? request, out string error)
    {
        if (UseDbcFrameCheckBox.IsChecked == true)
        {
            return TryCreateDbcSendRequest(out request, out error);
        }

        request = null;
        error = string.Empty;
        var format = SendFormatBox.SelectedValue is CanFrameFormat selectedFormat
            ? selectedFormat
            : CanFrameFormat.Standard;
        if (!TryParseCanId(SendIdTextBox.Text, format, out var id))
        {
            error = format == CanFrameFormat.Standard
                ? T("OnlineConsole.Validation.StandardId", "标准 CAN ID 必须在 0x000 到 0x7FF 之间。")
                : T("OnlineConsole.Validation.ExtendedId", "扩展 CAN ID 必须在 0x00000000 到 0x1FFFFFFF 之间。");
            return false;
        }

        var channelIndex = SendChannelBox.SelectedValue is int channel ? channel : 0;
        var kind = SendKindBox.SelectedValue is CanFrameKind selectedKind
            ? selectedKind
            : CanFrameKind.Data;
        var dlc = SendDlcBox.SelectedValue is int selectedDlc ? selectedDlc : 0;
        try
        {
            CanDeviceFrame frame;
            if (kind == CanFrameKind.Remote)
            {
                frame = CanDeviceFrame.CreateClassicRemoteFrame(id, format, dlc);
            }
            else
            {
                var bytes = ParseDataBytes(SendDataTextBox.Text);
                if (bytes.Length != dlc)
                {
                    error = F(
                        "OnlineConsole.Validation.DataLengthFormat",
                        "DLC 为 {0} 时必须填写 {1} 个数据字节，当前为 {2} 个。",
                        dlc,
                        dlc,
                        bytes.Length);
                    return false;
                }

                frame = CanDeviceFrame.CreateClassicDataFrame(id, format, bytes);
            }

            request = new CanSendRequest(channelIndex, frame);
            return true;
        }
        catch (FormatException exception)
        {
            error = exception.Message;
            return false;
        }
        catch (ArgumentException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private bool TryCreateDbcSendRequest(out CanSendRequest? request, out string error)
    {
        request = null;
        error = string.Empty;
        if (DbcMessageBox.SelectedItem is not DbcMessageChoice choice)
        {
            error = T("OnlineConsole.Validation.SelectDbcMessage", "请先选择 DBC 报文。");
            return false;
        }

        if (!choice.IsSupported)
        {
            error = T(
                "OnlineConsole.Validation.ClassicOnly",
                "当前设备只支持 0-8 字节 Classic CAN 报文，不能发送该 DBC 报文。");
            return false;
        }

        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        var enumerations = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in _dbcSignalValues)
        {
            if (!TryParseSignalValue(row.Signal, row.ValueText, out var value, out var enumRaw))
            {
                error = F(
                    "OnlineConsole.Validation.SignalValueFormat",
                    "信号“{0}”的值“{1}”无效。",
                    row.Name,
                    row.ValueText);
                return false;
            }

            if (enumRaw is { } known) enumerations.Add(row.Name, known);
            else values.Add(row.Name, value);
        }

        var encoded = _messageEncoder.Encode(choice.Message, values, enumerations);
        if (!encoded.Succeeded)
        {
            error = encoded.Error ?? T("OnlineConsole.Validation.DbcEncode", "DBC 报文编码失败。");
            return false;
        }

        var channelIndex = SendChannelBox.SelectedValue is int channel ? channel : 0;
        request = new CanSendRequest(
            channelIndex,
            CanDeviceFrame.CreateClassicDataFrame(
                choice.Message.Id,
                choice.Message.Format,
                encoded.Data.ToArray()));
        return true;
    }

    internal static bool TryParseSignalValue(CanSignalDefinition signal, string text, out double value, out long? enumRaw)
    {
        enumRaw = signal.ValueDescriptions.FirstOrDefault(item =>
            string.Equals(item.Text, text.Trim(), StringComparison.OrdinalIgnoreCase))?.RawValue;
        value = 0;
        if (enumRaw.HasValue) return true;
        return (double.TryParse(
                    text,
                    NumberStyles.Float,
                    CultureInfo.CurrentCulture,
                    out value) ||
                double.TryParse(
                    text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out value)) &&
            double.IsFinite(value);
    }

    private void PopulateDbcMessages()
    {
        var choices = _database?.Messages
            .OrderBy(message => message.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(message => new DbcMessageChoice(
                message,
                message.Dlc <= 8 && message.ProtocolRule.RequiredProtocol != CanProtocolType.CanFd,
                $"{FormatCanId(message.Id, message.Format)}  {message.Name}" +
                (message.Dlc <= 8 && message.ProtocolRule.RequiredProtocol != CanProtocolType.CanFd
                    ? string.Empty
                    : T("OnlineConsole.UnsupportedSuffix", "  [设备不支持]"))))
            .ToArray() ?? Array.Empty<DbcMessageChoice>();
        DbcMessageBox.ItemsSource = choices;
        DbcMessageBox.SelectedIndex = choices.Length > 0 ? 0 : -1;
        UseDbcFrameCheckBox.IsEnabled = choices.Length > 0;
        if (choices.Length == 0)
        {
            UseDbcFrameCheckBox.IsChecked = false;
        }
    }

    private void DbcSource_Changed(object sender, RoutedEventArgs e)
    {
        var useDbc = UseDbcFrameCheckBox.IsChecked == true;
        DbcFramePanel.Visibility = useDbc ? Visibility.Visible : Visibility.Collapsed;
        RawFramePanel.Visibility = useDbc ? Visibility.Collapsed : Visibility.Visible;
        UpdateSendSummary();
    }

    private void DbcMessage_Changed(object sender, SelectionChangedEventArgs e)
    {
        foreach (var row in _dbcSignalValues)
        {
            row.PropertyChanged -= DbcSignalValue_PropertyChanged;
        }

        _dbcSignalValues.Clear();
        if (DbcMessageBox.SelectedItem is DbcMessageChoice choice)
        {
            foreach (var signal in choice.Message.Signals)
            {
                var row = new DbcSignalValueRow(
                    signal,
                    signal.Offset.ToString("G", CultureInfo.CurrentCulture));
                row.PropertyChanged += DbcSignalValue_PropertyChanged;
                _dbcSignalValues.Add(row);
            }
        }

        UpdateSendSummary();
    }

    private void DbcSignalValue_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UpdateSendSummary();

    private static byte[] ParseDataBytes(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<byte>();
        }

        var tokens = text.Split(
            new[] { ' ', '\t', ',', ';', '-' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length > 8)
        {
            throw new FormatException(T(
                "OnlineConsole.Validation.TooManyBytes",
                "Classic CAN 最多允许 8 个数据字节。"));
        }

        var result = new byte[tokens.Length];
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? tokens[index][2..]
                : tokens[index];
            if (token.Length is < 1 or > 2 ||
                !byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result[index]))
            {
                throw new FormatException(F(
                    "OnlineConsole.Validation.InvalidByteFormat",
                    "“{0}”不是有效的十六进制字节。",
                    tokens[index]));
            }
        }

        return result;
    }

    private static bool TryParseCanId(string text, CanFrameFormat format, out uint id)
    {
        var token = text.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            token = token[2..];
        }

        return uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id) &&
            id <= (format == CanFrameFormat.Standard ? 0x7FFu : 0x1FFFFFFFu);
    }

    private void SendField_Changed(object sender, EventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        SendDataTextBox.IsEnabled = SendKindBox.SelectedValue is not CanFrameKind.Remote;
        UpdateSendSummary();
        RefreshTransmitRuns();
    }

    private void UpdateSendSummary()
    {
        if (!TryCreateSendRequest(out var request, out var error))
        {
            SendSummaryText.Text = error;
            SendSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            return;
        }

        SendSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59));
        SendSummaryText.Text =
            $"CAN{request!.ChannelIndex + 1}  " +
            $"{FormatCanId(request.Frame.Id, request.Frame.Format)}  " +
            $"{(request.Frame.Format == CanFrameFormat.Standard ? "STD" : "EXT")}  " +
            $"{(request.Frame.Kind == CanFrameKind.Data ? "DATA" : "RTR")}  " +
            $"DLC {request.Frame.DlcCode}  " +
            string.Join(" ", request.Frame.Data.Select(value => value.ToString("X2")));
    }

    private void FrameFilter_Changed(object sender, EventArgs e)
    {
        _displayAnchor = null;
        if (DisplayHistoryScrollBar is not null) DisplayHistoryScrollBar.Value = 0;
        SubmitDisplayQuery();
    }

    private void DisplayChannel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingChoices || ChannelFilterBox.SelectedValue is not int channel ||
            !_workspace.SelectDisplayChannel(channel))
        {
            return;
        }

        SyncDisplaySource();
        SubmitDisplayQuery();
    }

    private void SyncDisplaySource()
    {
        var source = _workspace.DisplaySource;
        if (_displayPump is null || source == _shownDisplaySource)
        {
            return;
        }

        _shownDisplaySource = source;
        _frames.Clear();
        _aggregateFrames.Clear();
        _displayPage = null;
        _displayAnchor = null;
        _queryRevision = _displayPump.SetSource(source);
    }

    private void FrameViewMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        var aggregate = FrameViewModeBox.SelectedValue is OnlineFrameViewMode.Aggregate;
        FrameGrid.Visibility = aggregate ? Visibility.Collapsed : Visibility.Visible;
        AggregateFrameGrid.Visibility = aggregate ? Visibility.Visible : Visibility.Collapsed;
        _frames.Clear();
        _aggregateFrames.Clear();
        _displayAnchor = null;
        _displaySort = null;
        foreach (var column in FrameGrid.Columns.Concat(AggregateFrameGrid.Columns)) column.SortDirection = null;
        DisplayHistoryScrollBar.Value = 0;
        SubmitDisplayQuery();
    }

    private void SubmitDisplayQuery()
    {
        if (_displayPump is null || _updatingDisplay) return;
        var aggregate = AggregateFrameGrid.Visibility == Visibility.Visible;
        var grid = aggregate ? AggregateFrameGrid : FrameGrid;
        var pageSize = VisibleRowCapacity(grid);
        var follow = !aggregate && PauseAutoScrollCheckBox.IsChecked != true;
        var query = new OnlineDisplayQuery(
            null,
            DirectionFilterBox.SelectedValue as CanFrameDirection?,
            IdFilterTextBox.Text.Trim(), aggregate, follow,
            follow ? 0 : (int)DisplayHistoryScrollBar.Value, pageSize,
            aggregate || follow ? null : _displayAnchor, _displaySort, _displaySortDescending);
        if (query == _displayQuery) return;
        _displayQuery = query;
        _queryRevision = _displayPump.SetQuery(query);
    }

    private void DisplayHistoryScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingDisplay || _displayPump is null) return;
        _updatingDisplay = true;
        if (FrameGrid.Visibility == Visibility.Visible) PauseAutoScrollCheckBox.IsChecked = true;
        _displayAnchor = null;
        _updatingDisplay = false;
        SubmitDisplayQuery();
    }

    private void DisplayGrid_SizeChanged(object sender, SizeChangedEventArgs e) => SubmitDisplayQuery();

    private void DisplayGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var member = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(member) && e.Column is DataGridBoundColumn { Binding: Binding binding })
            member = binding.Path?.Path;
        _displaySortDescending = e.Column.SortDirection == ListSortDirection.Ascending;
        foreach (var column in ((DataGrid)sender).Columns) column.SortDirection = null;
        e.Column.SortDirection = _displaySortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        _displaySort = member;
        _displayAnchor = null;
        SubmitDisplayQuery();
    }

    private void PauseAutoScroll_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingDisplay) return;
        _displayAnchor = PauseAutoScrollCheckBox.IsChecked == true
            ? _displayPage?.Frames.FirstOrDefault()?.SessionSequence : null;
        SubmitDisplayQuery();
    }

    private void DisplayGrid_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        DisplayHistoryScrollBar.Value = Math.Clamp(
            DisplayHistoryScrollBar.Value - Math.Sign(e.Delta) * 3,
            0, DisplayHistoryScrollBar.Maximum);
        e.Handled = true;
    }

    private void DisplayGrid_KeyDown(object sender, KeyEventArgs e)
    {
        var offset = e.Key switch
        {
            Key.PageUp => DisplayHistoryScrollBar.Value - DisplayHistoryScrollBar.LargeChange,
            Key.PageDown => DisplayHistoryScrollBar.Value + DisplayHistoryScrollBar.LargeChange,
            Key.Home when Keyboard.Modifiers.HasFlag(ModifierKeys.Control) => 0,
            Key.End when Keyboard.Modifiers.HasFlag(ModifierKeys.Control) => DisplayHistoryScrollBar.Maximum,
            _ => double.NaN
        };
        if (!double.IsNaN(offset))
        {
            DisplayHistoryScrollBar.Value = Math.Clamp(offset, 0, DisplayHistoryScrollBar.Maximum);
            e.Handled = true;
        }
    }

    private void ClearFrames_Click(object sender, RoutedEventArgs e)
    {
        _frames.Clear();
        _aggregateFrames.Clear();
        _displayPage = null;
        _displayAnchor = null;
        if (_displayPump is not null) _queryRevision = _displayPump.Clear();
        SubmitDisplayQuery();
    }

    internal static int VisibleRowCapacity(DataGrid grid)
    {
        var viewport = FindVisualChild<ScrollContentPresenter>(grid);
        if (viewport is null || viewport.ActualHeight <= 0) return 40;
        var rowHeight = double.IsFinite(grid.RowHeight) && grid.RowHeight > 0 ? grid.RowHeight : 28;
        return Math.Clamp((int)Math.Floor(viewport.ActualHeight / rowHeight), 1, 128);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } descendant) return descendant;
        }
        return null;
    }

    internal OnlineHistorySettingsWindow CreateConsoleSettings()
    {
        var dialog = new OnlineHistorySettingsWindow(
            OnlineHistorySetting.StreamCapacity, _workspace.DisplayPump.Model.RawFrameCapacity);
        dialog.ConfigureRecording(_recordingPreferences, _workspace.RecordingSnapshot?.IsRecording != true);
        var capabilities = _workspace.ActiveSession?.Device.Capabilities;
        dialog.FirstChannel.Load(Can1ProtocolBox, Can1BitrateBox, Can1DataBitrateBox, Can1ModeBox,
            Can1TerminationCheckBox, Can1AcceptanceCodeBox, Can1AcceptanceMaskBox, Can1AcceptanceModeBox,
            capabilities?.SupportsTermination == true);
        dialog.SecondChannel.Load(Can2ProtocolBox, Can2BitrateBox, Can2DataBitrateBox, Can2ModeBox,
            Can2TerminationCheckBox, Can2AcceptanceCodeBox, Can2AcceptanceMaskBox, Can2AcceptanceModeBox,
            capabilities?.SupportsTermination == true);
        dialog.ShowChannels(_workspace.ActiveSession?.Device.Capabilities.ChannelCount ?? 2);
        dialog.ValidateChannels = () => ValidateChannelSettings(dialog.FirstChannel) &&
                                        ValidateChannelSettings(dialog.SecondChannel);
        dialog.FirstChannel.ConfigureCommands(
            () => StartChannelFromSettingsAsync(dialog.FirstChannel, 0),
            () => RunChannelCommandAsync(() => _workspace.StopChannelAsync(0)),
            () => (StartCan1Button.IsEnabled, StopCan1Button.IsEnabled, Can1StatusText.Text));
        dialog.SecondChannel.ConfigureCommands(
            () => StartChannelFromSettingsAsync(dialog.SecondChannel, 1),
            () => RunChannelCommandAsync(() => _workspace.StopChannelAsync(1)),
            () => (StartCan2Button.IsEnabled, StopCan2Button.IsEnabled, Can2StatusText.Text));
        return dialog;
    }

    private static bool ValidateChannelSettings(OnlineChannelSettingsPanel panel) =>
        !panel.CanEdit || TryReadAcceptanceFilter(
            (TextBox)panel.FindName("AcceptanceCodeBox"),
            (TextBox)panel.FindName("AcceptanceMaskBox"),
            (ComboBox)panel.FindName("AcceptanceModeBox"), out _);

    private void ConsoleSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = CreateConsoleSettings();
        dialog.Owner = HostWindow;
        _openSettingsDialog = dialog;
        try
        {
            if (dialog.ShowDialog() == true) ApplyConsoleSettings(dialog);
        }
        finally { _openSettingsDialog = null; }
    }

    private async Task<CanOperationResult> StartChannelFromSettingsAsync(OnlineChannelSettingsPanel panel, int channelIndex)
    {
        if (_busy) return CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy);
        if (!panel.CanEdit || !TryReadAcceptanceFilter(
                (TextBox)panel.FindName("AcceptanceCodeBox"), (TextBox)panel.FindName("AcceptanceMaskBox"),
                (ComboBox)panel.FindName("AcceptanceModeBox"), out var filter))
            return CanOperationResult.Failure(CanDeviceErrorCode.ConfigurationNotSupported,
                T("OnlineConsole.Validation.FilterHex", "验收码和屏蔽码必须是有效的十六进制数。"));
        var configuration = panel.CreateConfiguration(channelIndex, filter);
        var result = await RunChannelCommandAsync(() => _workspace.ConfigureAndStartChannelAsync(configuration));
        // Configuration can succeed even when the subsequent start fails.
        if (_workspace.ActiveSession?.GetSnapshot().Channels.FirstOrDefault(
                channel => channel.ChannelIndex == channelIndex)?.Configuration == configuration)
        {
            if (channelIndex == 0)
            {
                panel.ApplyTo(Can1ProtocolBox, Can1BitrateBox, Can1DataBitrateBox, Can1ModeBox,
                    Can1TerminationCheckBox, Can1AcceptanceCodeBox, Can1AcceptanceMaskBox,
                    Can1AcceptanceModeBox, commandApplied: true);
                _can1AcceptanceFilter = filter!;
            }
            else
            {
                panel.ApplyTo(Can2ProtocolBox, Can2BitrateBox, Can2DataBitrateBox, Can2ModeBox,
                    Can2TerminationCheckBox, Can2AcceptanceCodeBox, Can2AcceptanceMaskBox,
                    Can2AcceptanceModeBox, commandApplied: true);
                _can2AcceptanceFilter = filter!;
            }
        }
        return result;
    }

    private async Task<CanOperationResult> RunChannelCommandAsync(Func<ValueTask<CanOperationResult>> operation)
    {
        if (_busy) return CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy);
        _busy = true;
        RefreshState();
        try { return await operation(); }
        finally { _busy = false; RefreshState(); }
    }

    internal void ApplyConsoleSettings(OnlineHistorySettingsWindow dialog)
    {
        try
        {
            if (dialog.RecordingPreferences is { } preferences && preferences != _recordingPreferences)
            {
                _recordingPreferenceStore.Save(preferences);
                _recordingPreferences = preferences;
            }
            dialog.FirstChannel.ApplyTo(Can1ProtocolBox, Can1BitrateBox, Can1DataBitrateBox, Can1ModeBox,
                Can1TerminationCheckBox, Can1AcceptanceCodeBox, Can1AcceptanceMaskBox, Can1AcceptanceModeBox);
            dialog.SecondChannel.ApplyTo(Can2ProtocolBox, Can2BitrateBox, Can2DataBitrateBox, Can2ModeBox,
                Can2TerminationCheckBox, Can2AcceptanceCodeBox, Can2AcceptanceMaskBox, Can2AcceptanceModeBox);
            ApplyAdvancedFilter_Click(this, new RoutedEventArgs());
            ApplyStreamCapacity(dialog.Value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowError(T("OnlineConsole.Recording.SettingsSaveFailed", "无法保存记录设置"), exception.Message);
        }
    }

    internal void ApplyStreamCapacity(int capacity)
    {
        if (_displayPump is not null) _queryRevision = _displayPump.SetCapacity(capacity);
    }

    private void ToggleSendPanel_Click(object sender, RoutedEventArgs e)
    {
        if (_sendPanelExpanded && SendPanelColumn.ActualWidth > 0)
        {
            _expandedSendPanelWidth = Math.Clamp(SendPanelColumn.ActualWidth, 360, 760);
        }

        _sendPanelExpanded = !_sendPanelExpanded;
        SendPanelColumn.MinWidth = _sendPanelExpanded ? 360 : 0;
        SendPanelColumn.Width = _sendPanelExpanded
            ? new GridLength(_expandedSendPanelWidth)
            : new GridLength(0);
        SendPanelSplitterColumn.Width = _sendPanelExpanded ? new GridLength(8) : new GridLength(36);
        SendPanelSplitter.Visibility = _sendPanelExpanded ? Visibility.Visible : Visibility.Collapsed;
        Controls.ButtonIcon.SetGlyph(SendPanelRailButton, _sendPanelExpanded
            ? Controls.ButtonIcon.ChevronRight : Controls.ButtonIcon.ChevronLeft);
        SendPanelRailButton.ToolTip = _sendPanelExpanded
            ? T("OnlineConsole.Action.CollapseSendPanel", "收起发送面板")
            : T("OnlineConsole.Action.ExpandSendPanel", "展开发送面板");
    }

    private void InitializeSendPanelWidth()
    {
        if (_sendPanelWidthInitialized)
        {
            return;
        }

        _sendPanelWidthInitialized = true;
        _expandedSendPanelWidth = ActualWidth > 0 && ActualWidth < 1100 ? 360 : 400;
        SendPanelColumn.Width = new GridLength(_expandedSendPanelWidth);
    }

    private async Task ExecuteBusyAsync(Func<Task> operation)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        RefreshState();
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            ConsoleStatusText.Text = T("OnlineConsole.Status.Canceled", "操作已取消。");
        }
        catch (Exception exception)
        {
            ShowError(T("OnlineConsole.Title.OperationFailed", "在线设备操作失败"), exception.Message);
        }
        finally
        {
            _busy = false;
            RefreshState();
        }
    }

    private void Workspace_StateChanged(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _stateDirty, 1);
        _displayRefresh.Request();
    }

    private void DisplayPump_PageAvailable(object? sender, EventArgs e) => _displayRefresh.Request();

    private void AcknowledgeIntegrityAlert_Click(object sender, RoutedEventArgs e)
    {
        if (AcknowledgeIntegrityAlertButton.Tag is long revision)
            _workspace.AcknowledgeIntegrityAlert(revision);
        RefreshState();
    }

    private void ApplyIntegrityAlert(OnlineIntegrityAlertSnapshot alert)
    {
        if (alert.Diagnostic is null) return;
        var integrityText = IntegrityText.Text;
        SetIntegrity(integrityText + " | " + T(alert.RequiresAcknowledgement
            ? "OnlineConsole.Integrity.Unacknowledged" : "OnlineConsole.Integrity.Acknowledged",
            alert.RequiresAcknowledgement ? "完整性告警：待确认" : "完整性告警：已确认"), false);
        IntegrityBadge.ToolTip = $"{alert.Diagnostic.ObservedAt:yyyy-MM-dd HH:mm:ss.fff}  {alert.Diagnostic.Code}\n{alert.Diagnostic.DiagnosticMessage}";
        if (alert.AcknowledgedAt is { } acknowledgedAt)
            IntegrityBadge.ToolTip += Environment.NewLine + F("OnlineConsole.Integrity.AcknowledgedAt",
                "确认时间：{0}", acknowledgedAt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        if (!alert.RequiresAcknowledgement)
        {
            IntegrityBadge.Background = new SolidColorBrush(Color.FromRgb(254, 243, 199));
            IntegrityBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            IntegrityText.Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14));
        }
    }

    private void SetIntegrity(string text, bool healthy)
    {
        IntegrityText.Text = text;
        IntegrityBadge.Background = new SolidColorBrush(
            healthy ? Color.FromRgb(220, 252, 231) : Color.FromRgb(254, 226, 226));
        IntegrityBadge.BorderBrush = new SolidColorBrush(
            healthy ? Color.FromRgb(34, 197, 94) : Color.FromRgb(239, 68, 68));
        IntegrityText.Foreground = new SolidColorBrush(
            healthy ? Color.FromRgb(22, 101, 52) : Color.FromRgb(153, 27, 27));
    }

    private void ShowOperationError(string title, CanDeviceError? error) =>
        ShowError(
            title,
            error is null
                ? T("OnlineConsole.Error.Unknown", "未知设备错误。")
                : $"{FormatErrorCode(error.Code)}\n{error.DiagnosticMessage}\n{error.AdapterErrorCode}".Trim());

    private void ShowError(string title, string message)
    {
        if (_workspace.IsShuttingDown) { ConsoleStatusText.Text = message; return; }
        ConsoleStatusText.Text = message;
        MessageBox.Show(HostWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static string T(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as string ?? fallback;

    private static string F(string key, string fallback, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, T(key, fallback), arguments);

    private static string FormatBitrate(int bitrate) => bitrate switch
    {
        >= 1_000_000 => $"{bitrate / 1_000_000d:0.###} Mbit/s",
        > 0 => $"{bitrate / 1_000d:0.###} kbit/s",
        _ => "--",
    };

    private static string FormatMode(CanChannelMode? mode) => mode switch
    {
        CanChannelMode.Normal => T("OnlineConsole.Choice.Normal", "正常"),
        CanChannelMode.ListenOnly => T("OnlineConsole.Choice.ListenOnly", "只听"),
        CanChannelMode.SelfReception => T("OnlineConsole.Choice.SelfReception", "自发自收"),
        _ => "--",
    };

    private static string FormatState(CanChannelState state) => state switch
    {
        CanChannelState.Unconfigured => T("OnlineConsole.ChannelState.Unconfigured", "未配置"),
        CanChannelState.Configured => T("OnlineConsole.ChannelState.Configured", "已配置"),
        CanChannelState.Starting => T("OnlineConsole.ChannelState.Starting", "正在启动"),
        CanChannelState.Running => T("OnlineConsole.ChannelState.Running", "运行中"),
        CanChannelState.Stopping => T("OnlineConsole.ChannelState.Stopping", "正在停止"),
        CanChannelState.Faulted => T("OnlineConsole.ChannelState.Faulted", "故障"),
        _ => state.ToString(),
    };

    private static string FormatErrorCode(CanDeviceErrorCode code) => code switch
    {
        CanDeviceErrorCode.DriverUnavailable => T("OnlineConsole.Error.DriverUnavailable", "驱动或 SDK 不可用"),
        CanDeviceErrorCode.DeviceNotFound => T("OnlineConsole.Error.DeviceNotFound", "未找到设备"),
        CanDeviceErrorCode.DeviceBusy => T("OnlineConsole.Error.DeviceBusy", "设备或发送任务正忙"),
        CanDeviceErrorCode.DeviceDisconnected => T("OnlineConsole.Error.DeviceDisconnected", "设备已断开"),
        CanDeviceErrorCode.ChannelStateInvalid => T("OnlineConsole.Error.ChannelStateInvalid", "通道状态或发送锁不允许此操作"),
        CanDeviceErrorCode.ConfigurationNotSupported => T("OnlineConsole.Error.ConfigurationNotSupported", "当前设备不支持该配置"),
        CanDeviceErrorCode.SendFailed => T("OnlineConsole.Error.SendFailed", "发送失败"),
        CanDeviceErrorCode.ReceiveFailed => T("OnlineConsole.Error.ReceiveFailed", "接收失败"),
        CanDeviceErrorCode.CloseFailed => T("OnlineConsole.Error.CloseFailed", "关闭设备失败"),
        _ => code.ToString(),
    };

    private static string FormatCanId(uint id, CanFrameFormat format) =>
        format == CanFrameFormat.Standard ? $"0x{id:X3}" : $"0x{id:X8}";

    private static string FormatDeviceRelativeTime(OnlineCanFrame frame) =>
        FormatDeviceRelativeTime(
            frame.DeviceRelativeTimeSeconds,
            frame.DeviceTimestampResolutionSeconds);

    private static string FormatDeviceRelativeTime(
        double? relativeTimeSeconds,
        double? timestampResolutionSeconds)
    {
        if (relativeTimeSeconds is not { } seconds || !double.IsFinite(seconds))
        {
            return "--";
        }

        var resolution = timestampResolutionSeconds;
        var fractionalDigits = resolution is > 0 and var finiteResolution &&
            double.IsFinite(finiteResolution)
                ? GetFractionalSecondDigits(finiteResolution)
                : 3;
        var sign = seconds < 0 ? "-" : string.Empty;
        var absoluteSeconds = Math.Abs(seconds);
        var wholeSeconds = Math.Floor(absoluteSeconds);
        var hours = (long)(wholeSeconds / 3600);
        var minutes = (int)((wholeSeconds % 3600) / 60);
        var secondPart = wholeSeconds % 60;
        if (fractionalDigits == 0)
        {
            return $"{sign}{hours:00}:{minutes:00}:{secondPart:00}";
        }

        var scale = Math.Pow(10, fractionalDigits);
        var fractional = (long)Math.Round(
            (absoluteSeconds - wholeSeconds) * scale,
            MidpointRounding.AwayFromZero);
        if (fractional >= scale)
        {
            wholeSeconds++;
            fractional = 0;
            hours = (long)(wholeSeconds / 3600);
            minutes = (int)((wholeSeconds % 3600) / 60);
            secondPart = wholeSeconds % 60;
        }

        return $"{sign}{hours:00}:{minutes:00}:{secondPart:00}." +
            fractional.ToString($"D{fractionalDigits}", CultureInfo.InvariantCulture);
    }

    private static int GetFractionalSecondDigits(double resolutionSeconds)
    {
        for (var digits = 0; digits <= 9; digits++)
        {
            var scaled = resolutionSeconds * Math.Pow(10, digits);
            if (Math.Abs(scaled - Math.Round(scaled)) <= 1e-9)
            {
                return digits;
            }
        }

        return 9;
    }

    private static string FormatDeviceDurationMilliseconds(
        TimeSpan duration,
        double? timestampResolutionSeconds)
    {
        var fractionalDigits = timestampResolutionSeconds is > 0 and var resolution &&
            double.IsFinite(resolution)
                ? GetFractionalSecondDigits(resolution * 1000)
                : 3;
        return $"{duration.TotalMilliseconds.ToString(
            $"N{fractionalDigits}",
            CultureInfo.CurrentCulture)} ms";
    }

    internal static bool TryCreateTimeSpanFromMilliseconds(
        double value,
        bool allowZero,
        out TimeSpan result) =>
        TryCreateTimeSpan(value, allowZero, TimeSpan.FromMilliseconds, out result);

    internal static bool TryCreateTimeSpanFromSeconds(
        double value,
        bool allowZero,
        out TimeSpan result) =>
        TryCreateTimeSpan(value, allowZero, TimeSpan.FromSeconds, out result);

    private static bool TryCreateTimeSpan(
        double value,
        bool allowZero,
        Func<double, TimeSpan> factory,
        out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (!double.IsFinite(value) || value < 0 || !allowZero && value == 0)
        {
            return false;
        }

        try
        {
            result = factory(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private sealed record Choice<T>(string Label, T Value);

    private sealed record DbcMessageChoice(
        CanMessageDefinition Message,
        bool IsSupported,
        string Label);

    private sealed class DbcSignalValueRow : INotifyPropertyChanged
    {
        private string _valueText;

        public DbcSignalValueRow(CanSignalDefinition signal, string valueText)
        {
            Signal = signal;
            _valueText = valueText;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public CanSignalDefinition Signal { get; }

        public string Name => Signal.Name;

        public string Unit => Signal.Unit;

        public string ValueText
        {
            get => _valueText;
            set
            {
                if (_valueText == value)
                {
                    return;
                }

                _valueText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ValueText)));
            }
        }
    }

    private enum OnlineFrameViewMode
    {
        Stream,
        Aggregate,
    }

    internal readonly record struct OnlineAggregateKey(
        int ChannelIndex,
        CanFrameDirection Direction,
        uint Id,
        CanFrameFormat Format,
        CanFrameKind Kind)
    {
        public static OnlineAggregateKey From(OnlineCanFrame frame) =>
            new(
                frame.ChannelIndex,
                frame.Direction,
                frame.Frame.Id,
                frame.Frame.Format,
                frame.Frame.Kind);
    }

    internal sealed class OnlineAggregateFrameRow : INotifyPropertyChanged
    {
        private Guid _sessionId;
        private double? _lastRelativeTimeSeconds;
        private double? _timestampResolutionSeconds;
        private TimeSpan? _lastPeriod;
        private long _lastSequence;
        private long _count;
        private int _dlc;
        private CanFrameKind _kind;

        private OnlineAggregateFrameRow(OnlineCanFrame frame)
        {
            _sessionId = frame.SessionId;
            Key = OnlineAggregateKey.From(frame);
            FirstTimestampSeconds = frame.DeviceRelativeTimeSeconds;
            _lastRelativeTimeSeconds = frame.DeviceRelativeTimeSeconds;
            _timestampResolutionSeconds = frame.DeviceTimestampResolutionSeconds;
            _lastSequence = frame.SessionSequence;
            _count = 1;
            _dlc = frame.Frame.DlcCode;
            _kind = frame.Frame.Kind;
            DataBytes = new ObservableCollection<AggregateByteCell>(
                frame.Frame.Data.Select(value => new AggregateByteCell(value)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public OnlineAggregateKey Key { get; }

        public double? FirstTimestampSeconds { get; }

        public int ChannelIndex => Key.ChannelIndex;

        public string ChannelText => $"CAN{ChannelIndex + 1}";

        public CanFrameDirection Direction => Key.Direction;

        public string DirectionText => Direction == CanFrameDirection.Receive ? "Rx" : "Tx";

        public string IdText => FormatCanId(Key.Id, Key.Format);

        public string FormatText => Key.Format == CanFrameFormat.Standard
            ? T("OnlineConsole.Format.Standard", "标准")
            : T("OnlineConsole.Format.Extended", "扩展");

        public string KindText => _kind == CanFrameKind.Data
            ? T("OnlineConsole.Kind.Data", "数据")
            : T("OnlineConsole.Kind.Remote", "远程");

        public long LastSequence => _lastSequence;

        public string LastTimeText => FormatDeviceRelativeTime(
            _lastRelativeTimeSeconds,
            _timestampResolutionSeconds);

        public long Count => _count;

        public string PeriodText => _lastPeriod is null
            ? "--"
            : FormatDeviceDurationMilliseconds(
                _lastPeriod.Value,
                _timestampResolutionSeconds);

        public int Dlc => _dlc;

        public ObservableCollection<AggregateByteCell> DataBytes { get; }

        public static OnlineAggregateFrameRow From(OnlineCanFrame frame) => new(frame);

        public void ApplySnapshot(OnlineAggregateSnapshot snapshot, long now)
        {
            var frame = snapshot.Frame;
            var changed = _sessionId != frame.SessionId || _lastSequence != frame.SessionSequence || _count != snapshot.Count;
            _sessionId = frame.SessionId;
            _lastRelativeTimeSeconds = frame.DeviceRelativeTimeSeconds;
            _timestampResolutionSeconds = frame.DeviceTimestampResolutionSeconds;
            _lastSequence = frame.SessionSequence;
            _count = snapshot.Count;
            _lastPeriod = snapshot.PeriodSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
            _dlc = frame.Frame.DlcCode;
            _kind = frame.Frame.Kind;
            while (DataBytes.Count > frame.Frame.Data.Count) DataBytes.RemoveAt(DataBytes.Count - 1);
            for (var i = 0; i < frame.Frame.Data.Count; i++)
            {
                if (i == DataBytes.Count) DataBytes.Add(new AggregateByteCell(frame.Frame.Data[i]));
                DataBytes[i].ApplyBatch(frame.Frame.Data[i], snapshot.ChangedUntil[i] > now, snapshot.ChangedUntil[i]);
                DataBytes[i].ClearExpired(now);
            }
            if (changed)
            {
                foreach (var name in new[] { nameof(LastSequence), nameof(LastTimeText), nameof(Count),
                    nameof(PeriodText), nameof(Dlc), nameof(KindText) })
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }

        public bool ClearExpiredHighlights(long nowTicks)
        {
            foreach (var cell in DataBytes) cell.ClearExpired(nowTicks);
            return DataBytes.Any(cell => cell.IsChanged);
        }
    }

    internal sealed class AggregateByteCell : INotifyPropertyChanged
    {
        private byte _value;
        private long _changedUntil;

        public AggregateByteCell(byte value)
        {
            _value = value;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public byte Value => _value;

        public string Text => _value.ToString("X2");

        public bool IsChanged => _changedUntil > 0;

        public void ApplyBatch(byte value, bool changed, long changedUntil)
        {
            var textChanged = _value != value;
            var wasChanged = IsChanged;
            _value = value;
            if (changed)
            {
                _changedUntil = changedUntil;
            }

            if (textChanged)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            }

            if (wasChanged != IsChanged)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChanged)));
            }
        }

        public void ClearExpired(long nowTicks)
        {
            if (_changedUntil <= 0 || nowTicks < _changedUntil)
            {
                return;
            }

            _changedUntil = 0;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChanged)));
        }
    }

    private sealed class OnlineFrameRow : INotifyPropertyChanged
    {
        private OnlineCanFrame _frame;
        private string? _timeText;
        private string? _idText;
        private string? _formatText;
        private string? _kindText;
        private string? _dataText;

        private OnlineFrameRow(OnlineCanFrame frame)
        {
            _frame = frame;
        }

        public long Sequence => _frame.SessionSequence;

        public string TimeText => _timeText ??= FormatDeviceRelativeTime(_frame);

        public int ChannelIndex => _frame.ChannelIndex;

        public string ChannelText => _frame.ChannelIndex == 0 ? "CAN1" : "CAN2";

        public CanFrameDirection Direction => _frame.Direction;

        public string DirectionText =>
            _frame.Direction == CanFrameDirection.Receive ? "Rx" : "Tx";

        public string IdText => _idText ??= FormatCanId(_frame.Frame.Id, _frame.Frame.Format);

        public string FormatText => _formatText ??=
            _frame.Frame.Format == CanFrameFormat.Standard
                ? T("OnlineConsole.Format.Standard", "标准")
                : T("OnlineConsole.Format.Extended", "扩展");

        public string KindText => _kindText ??=
            _frame.Frame.Kind == CanFrameKind.Data
                ? T("OnlineConsole.Kind.Data", "数据")
                : T("OnlineConsole.Kind.Remote", "远程");

        public int Dlc => _frame.Frame.DlcCode;

        public string DataText => _dataText ??= string.Join(
            " ",
            _frame.Frame.Data.Select(value => value.ToString("X2")));

        public static OnlineFrameRow From(OnlineCanFrame frame) =>
            new(frame);

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Matches(OnlineCanFrame frame) =>
            _frame.SessionId == frame.SessionId && _frame.SessionSequence == frame.SessionSequence;

        public void Apply(OnlineCanFrame frame)
        {
            if (Matches(frame)) return;
            _frame = frame;
            _timeText = _idText = _formatText = _kindText = _dataText = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    private sealed record TransmitRunRow(
        Guid DefinitionId,
        string Name,
        string ChannelText,
        bool IsRunning,
        string MethodText,
        string PeriodText,
        string PlanText,
        long PlannedCount,
        long SuccessfulCount,
        long FailedCount,
        long MissedCount,
        string ElapsedText,
        string LastResultText,
        string StartedAtText,
        string EndedAtText,
        string StateText)
    {
        public static TransmitRunRow From(PeriodicTransmitRunSnapshot snapshot) =>
            new(
                snapshot.DefinitionId,
                snapshot.Name,
                $"CAN{snapshot.ChannelIndex + 1}",
                snapshot.IsRunning,
                T("OnlineConsole.Periodic.Method.Software", "软件"),
                $"{snapshot.Period.TotalMilliseconds:0.###} ms",
                snapshot.EndMode switch
                {
                    PeriodicTransmitEndMode.Count => F(
                        "OnlineConsole.Periodic.PlanCountFormat",
                        "{0:N0} 次",
                        snapshot.RequestedSendCount),
                    PeriodicTransmitEndMode.Duration => $"{snapshot.RequestedDuration.TotalSeconds:0.###} s",
                    _ => T("OnlineConsole.Periodic.PlanContinuous", "持续"),
                },
                snapshot.PlannedCount,
                snapshot.SuccessfulCount,
                snapshot.FailedCount,
                snapshot.MissedCount,
                $"{snapshot.Elapsed.TotalSeconds:0.0} s",
                snapshot.LastSendSucceeded switch
                {
                    true => T("OnlineConsole.Periodic.Result.Success", "成功"),
                    false => snapshot.LastError?.Code.ToString() ??
                        T("OnlineConsole.Periodic.Result.Failed", "失败"),
                    null => "--",
                },
                snapshot.StartedAt.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture),
                snapshot.EndedAt?.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture) ?? "--",
                snapshot.IsRunning
                    ? T("OnlineConsole.Periodic.State.Running", "运行中")
                    : FormatEndReason(snapshot.EndReason));

        private static string FormatEndReason(PeriodicTransmitEndReason reason) => reason switch
        {
            PeriodicTransmitEndReason.Completed => T("OnlineConsole.Periodic.End.Completed", "已完成"),
            PeriodicTransmitEndReason.UserStopped => T("OnlineConsole.Periodic.End.UserStopped", "用户停止"),
            PeriodicTransmitEndReason.StopAll => T("OnlineConsole.Periodic.End.StopAll", "停止全部"),
            PeriodicTransmitEndReason.TransmissionLocked => T("OnlineConsole.Periodic.End.TransmissionLocked", "发送锁定"),
            PeriodicTransmitEndReason.ChannelStopped => T("OnlineConsole.Periodic.End.ChannelStopped", "通道停止"),
            PeriodicTransmitEndReason.DeviceDisconnected => T("OnlineConsole.Periodic.End.DeviceDisconnected", "设备断开"),
            PeriodicTransmitEndReason.DriverError => T("OnlineConsole.Periodic.End.DriverError", "驱动错误"),
            PeriodicTransmitEndReason.SendFailed => T("OnlineConsole.Periodic.End.SendFailed", "发送失败"),
            PeriodicTransmitEndReason.AuditPersistenceFailed => T(
                "OnlineConsole.Periodic.End.AuditPersistenceFailed",
                "审计写入失败"),
            _ => reason.ToString(),
        };
    }
}
