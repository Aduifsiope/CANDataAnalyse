using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.App.Online;

public partial class OnlineCanWorkspaceControl
{
    private readonly ObservableCollection<TransmitListRow> _transmitListRows = new();
    private bool _transmitListBusy;

    private void InitializeTransmitList()
    {
        TransmitListGrid.ItemsSource = _transmitListRows;
        TransmitListChannelColumn.ItemsSource = new[]
        {
            new Choice<int>("CAN1", 0),
            new Choice<int>("CAN2", 1),
        };
        TransmitListModeColumn.ItemsSource = new[]
        {
            new Choice<TransmitListMode>("单次", TransmitListMode.Once),
            new Choice<TransmitListMode>("周期", TransmitListMode.Periodic),
        };
        TransmitListFormatColumn.ItemsSource = new[]
        {
            new Choice<CanFrameFormat>("标准", CanFrameFormat.Standard),
            new Choice<CanFrameFormat>("扩展", CanFrameFormat.Extended),
        };
        TransmitListKindColumn.ItemsSource = new[]
        {
            new Choice<CanFrameKind>("数据", CanFrameKind.Data),
            new Choice<CanFrameKind>("远程", CanFrameKind.Remote),
        };
        UpdateTransmitListCommandAvailability();
    }

    private void AddTransmitListRow_Click(object sender, RoutedEventArgs e)
    {
        var row = new TransmitListRow
        {
            Name = $"帧 {_transmitListRows.Count + 1}",
            ChannelIndex = SendChannelBox.SelectedValue is int channel ? channel : 0,
            IdText = "0x123",
            DataText = "00 00 00 00 00 00 00 00",
            Dlc = 8,
            Mode = TransmitListMode.Once,
            PeriodMilliseconds = "100",
        };
        AddTransmitListRow(row);
    }

    private void AddCurrentTransmitListRow_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCreateSendRequest(out var request, out var error))
        {
            ShowError("无法添加当前帧", error);
            return;
        }

        var row = TransmitListRow.FromRequest(
            request!,
            $"帧 {_transmitListRows.Count + 1}",
            PeriodMillisecondsTextBox.Text);
        AddTransmitListRow(row);
    }

    private void AddTransmitListRow(TransmitListRow row)
    {
        row.PropertyChanged += TransmitListRow_PropertyChanged;
        _transmitListRows.Add(row);
        TransmitListGrid.SelectedItem = row;
        TransmitListGrid.ScrollIntoView(row);
        UpdateTransmitListCommandAvailability();
        Dispatcher.BeginInvoke(
            () => BeginEditingTransmitListRow(row),
            DispatcherPriority.Input);
    }

    private void BeginEditingTransmitListRow(TransmitListRow row)
    {
        if (!_transmitListRows.Contains(row) || TransmitListGrid.Columns.Count < 2)
        {
            return;
        }

        var nameColumn = TransmitListGrid.Columns[1];
        TransmitListGrid.UpdateLayout();
        TransmitListGrid.ScrollIntoView(row, nameColumn);
        TransmitListGrid.SelectedItem = row;
        TransmitListGrid.CurrentCell = new DataGridCellInfo(row, nameColumn);
        TransmitListGrid.Focus();
        TransmitListGrid.BeginEdit();
    }

    private void DuplicateTransmitListRow_Click(object sender, RoutedEventArgs e)
    {
        if (TransmitListGrid.SelectedItem is not TransmitListRow selected)
        {
            return;
        }

        AddTransmitListRow(selected.Copy($"{selected.Name} - 副本"));
    }

    private void DeleteTransmitListRows_Click(object sender, RoutedEventArgs e)
    {
        var selected = TransmitListGrid.SelectedItems.Cast<TransmitListRow>().ToArray();
        foreach (var row in selected)
        {
            if (row.ActiveDefinitionId is not null)
            {
                continue;
            }

            row.PropertyChanged -= TransmitListRow_PropertyChanged;
            _transmitListRows.Remove(row);
        }

        UpdateTransmitListCommandAvailability();
    }

    private async void SendTransmitListOnce_Click(object sender, RoutedEventArgs e)
    {
        if (_transmitListBusy)
        {
            return;
        }

        var rows = _transmitListRows.Where(row => row.IsEnabled).ToArray();
        if (rows.Length == 0)
        {
            TransmitListStatusText.Text = "没有已启用的发送项。";
            return;
        }

        _transmitListBusy = true;
        UpdateTransmitCommandAvailability();
        var succeeded = 0;
        try
        {
            foreach (var row in rows)
            {
                if (!TryCreateSendRequest(row, out var request, out var error))
                {
                    row.StateText = $"无效：{error}";
                    continue;
                }

                var result = await _workspace.SendOnceAsync(request!);
                if (result.Succeeded)
                {
                    row.StateText = "已发送";
                    succeeded++;
                }
                else
                {
                    row.StateText = "发送失败";
                }
            }

            TransmitListStatusText.Text = $"已处理 {rows.Length} 项，成功发送 {succeeded} 项。";
        }
        catch (OperationCanceledException)
        {
            TransmitListStatusText.Text = "列表发送已取消。";
        }
        catch (Exception exception)
        {
            TransmitListStatusText.Text = $"列表发送失败：{exception.Message}";
        }
        finally
        {
            _transmitListBusy = false;
            UpdateTransmitCommandAvailability();
        }
    }

    private async void StartTransmitList_Click(object sender, RoutedEventArgs e)
    {
        if (_transmitListBusy)
        {
            return;
        }

        var rows = _transmitListRows.Where(row => row.IsEnabled).ToArray();
        if (rows.Length == 0)
        {
            TransmitListStatusText.Text = "没有已启用的发送项。";
            return;
        }

        _transmitListBusy = true;
        UpdateTransmitCommandAvailability();
        var started = 0;
        var sentOnce = 0;
        try
        {
            foreach (var row in rows)
            {
                if (!TryCreateSendRequest(row, out var request, out var frameError))
                {
                    row.StateText = $"无效：{frameError}";
                    continue;
                }

                if (row.Mode == TransmitListMode.Once)
                {
                    var sendResult = await _workspace.SendOnceAsync(request!);
                    row.StateText = sendResult.Succeeded ? "已发送" : "发送失败";
                    if (sendResult.Succeeded) sentOnce++;
                    continue;
                }

                if (!TryParsePositiveMilliseconds(row.PeriodMilliseconds, out var period))
                {
                    row.StateText = "周期无效";
                    continue;
                }

                if (row.ActiveDefinitionId is not null)
                {
                    row.StateText = "运行中";
                    continue;
                }

                var definition = PeriodicTransmitDefinition.Continuous(row.Name, request!, period);
                var result = _workspace.StartPeriodic(definition);
                if (!result.Succeeded)
                {
                    row.StateText = "启动失败";
                    continue;
                }

                row.ActiveDefinitionId = definition.Id;
                row.StateText = "运行中";
                started++;
            }

            TransmitListStatusText.Text = $"已启动 {started} 个周期任务，单次发送 {sentOnce} 项。";
            RefreshState();
        }
        catch (OperationCanceledException)
        {
            TransmitListStatusText.Text = "列表启动已取消。";
        }
        catch (Exception exception)
        {
            TransmitListStatusText.Text = $"列表启动失败：{exception.Message}";
        }
        finally
        {
            _transmitListBusy = false;
            UpdateTransmitCommandAvailability();
        }
    }

    private async void StopTransmitList_Click(object sender, RoutedEventArgs e)
    {
        var ids = _transmitListRows
            .Select(row => row.ActiveDefinitionId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        foreach (var id in ids)
        {
            await _workspace.StopPeriodicAsync(id);
        }

        RefreshState();
    }

    private void TransmitListGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateTransmitListCommandAvailability();

    private void TransmitListGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(UpdateTransmitListCommandAvailability, DispatcherPriority.Background);

    private void TransmitListRow_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UpdateTransmitListCommandAvailability();

    private void UpdateTransmitListCommandAvailability()
    {
        if (!IsInitialized)
        {
            return;
        }

        var hasSelection = TransmitListGrid.SelectedItem is TransmitListRow;
        var hasEnabledRows = _transmitListRows.Any(row => row.IsEnabled);
        var hasEnabledOneShotRows = _transmitListRows.Any(row => row.IsEnabled && row.Mode == TransmitListMode.Once);
        var hasEnabledPeriodicRows = _transmitListRows.Any(row => row.IsEnabled && row.Mode == TransmitListMode.Periodic);
        var hasRunningRows = _transmitListRows.Any(row => row.ActiveDefinitionId is not null);
        var hasSendableChannel = _workspace.ActiveSession?.GetSnapshot().Channels.Any(channel =>
            channel.State == CanChannelState.Running && channel.IsTransmitUnlocked &&
            !_workspace.IsInjectionChannelReserved(channel.ChannelIndex)) == true;
        var periodicAvailable = _workspace.ActiveSession?.Device.Capabilities.SoftwarePeriodicTransmit is not null;

        DuplicateTransmitListRowButton.IsEnabled = hasSelection && !_transmitListBusy;
        DeleteTransmitListRowsButton.IsEnabled = hasSelection && !_transmitListBusy;
        SendTransmitListOnceButton.IsEnabled = hasEnabledRows && hasSendableChannel && !_transmitListBusy;
        StartTransmitListButton.IsEnabled = hasSendableChannel && !_transmitListBusy &&
            (hasEnabledOneShotRows || hasEnabledPeriodicRows && periodicAvailable);
        StopTransmitListButton.IsEnabled = hasRunningRows && !_transmitListBusy;
    }

    private void RefreshTransmitListRunStates(IReadOnlyList<TransmitRunRow> runs)
    {
        foreach (var row in _transmitListRows)
        {
            if (row.ActiveDefinitionId is not { } id)
            {
                continue;
            }

            var run = runs.FirstOrDefault(item => item.DefinitionId == id);
            if (run is null)
            {
                row.ActiveDefinitionId = null;
                row.StateText = "已停止";
            }
            else if (run.IsRunning)
            {
                row.StateText = $"运行中 · {run.SuccessfulCount:N0}";
            }
            else
            {
                row.ActiveDefinitionId = null;
                row.StateText = run.StateText;
            }
        }

        UpdateTransmitListCommandAvailability();
    }

    private static bool TryParsePositiveMilliseconds(string text, out TimeSpan period)
    {
        period = TimeSpan.Zero;
        if (!(double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ||
              double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) ||
            !double.IsFinite(value) || value <= 0)
        {
            return false;
        }

        try
        {
            period = TimeSpan.FromMilliseconds(value);
            return period > TimeSpan.Zero;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private bool TryCreateSendRequest(
        TransmitListRow row,
        out CanSendRequest? request,
        out string error)
    {
        request = null;
        error = string.Empty;
        if (!TryParseCanId(row.IdText, row.Format, out var id))
        {
            error = row.Format == CanFrameFormat.Standard
                ? "标准 CAN ID 必须在 0x000 到 0x7FF 之间。"
                : "扩展 CAN ID 必须在 0x00000000 到 0x1FFFFFFF 之间。";
            return false;
        }

        try
        {
            CanDeviceFrame frame;
            if (row.Kind == CanFrameKind.Remote)
            {
                frame = CanDeviceFrame.CreateClassicRemoteFrame(id, row.Format, row.Dlc);
            }
            else
            {
                var data = ParseDataBytes(row.DataText);
                if (data.Length != row.Dlc)
                {
                    error = $"DLC 为 {row.Dlc} 时必须填写 {row.Dlc} 个数据字节，当前为 {data.Length} 个。";
                    return false;
                }

                frame = CanDeviceFrame.CreateClassicDataFrame(id, row.Format, data);
            }

            request = new CanSendRequest(row.ChannelIndex, frame);
            return true;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            error = exception.Message;
            return false;
        }
    }

    private enum TransmitListMode
    {
        Once,
        Periodic,
    }

    private sealed class TransmitListRow : INotifyPropertyChanged
    {
        private bool _isEnabled = true;
        private string _name = string.Empty;
        private int _channelIndex;
        private string _idText = "0x123";
        private string _dataText = string.Empty;
        private CanFrameFormat _format = CanFrameFormat.Standard;
        private CanFrameKind _kind = CanFrameKind.Data;
        private int _dlc;
        private TransmitListMode _mode;
        private string _periodMilliseconds = "100";
        private string _stateText = "就绪";

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsEnabled { get => _isEnabled; set => Set(ref _isEnabled, value); }
        public string Name { get => _name; set => Set(ref _name, value); }
        public int ChannelIndex { get => _channelIndex; set => Set(ref _channelIndex, value); }
        public string IdText { get => _idText; set => Set(ref _idText, value); }
        public string DataText { get => _dataText; set => Set(ref _dataText, value); }
        public CanFrameFormat Format { get => _format; set => Set(ref _format, value); }
        public CanFrameKind Kind { get => _kind; set => Set(ref _kind, value); }
        public int Dlc { get => _dlc; set => Set(ref _dlc, value); }
        public TransmitListMode Mode { get => _mode; set => Set(ref _mode, value); }
        public string PeriodMilliseconds { get => _periodMilliseconds; set => Set(ref _periodMilliseconds, value); }
        public string StateText { get => _stateText; set => Set(ref _stateText, value); }
        public Guid? ActiveDefinitionId { get; set; }

        public static TransmitListRow FromRequest(CanSendRequest request, string name, string period) =>
            new()
            {
                Name = name,
                ChannelIndex = request.ChannelIndex,
                IdText = $"0x{request.Frame.Id:X}",
                DataText = string.Join(" ", request.Frame.Data.Select(value => value.ToString("X2"))),
                Format = request.Frame.Format,
                Kind = request.Frame.Kind,
                Dlc = request.Frame.DlcCode,
                PeriodMilliseconds = period,
            };

        public TransmitListRow Copy(string name) => new()
        {
            IsEnabled = IsEnabled,
            Name = name,
            ChannelIndex = ChannelIndex,
            IdText = IdText,
            DataText = DataText,
            Format = Format,
            Kind = Kind,
            Dlc = Dlc,
            Mode = Mode,
            PeriodMilliseconds = PeriodMilliseconds,
        };

        private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
