using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.Online;

public partial class OnlineChannelSettingsPanel : UserControl
{
    private Func<Task<CanOperationResult>>? _start;
    private Func<Task<CanOperationResult>>? _stop;
    private Func<(bool CanStart, bool CanStop, string State)>? _state;
    private bool _supportsCanFd;
    private bool _supportsTermination;

    public OnlineChannelSettingsPanel()
    {
        InitializeComponent();
        ButtonIcon.SetGlyph(StartChannelButton, ButtonIcon.Play);
        ButtonIcon.SetGlyph(StopChannelButton, ButtonIcon.Stop);
        StartChannelButton.SetResourceReference(Button.ContentTemplateProperty, "IconButtonContent");
        StopChannelButton.SetResourceReference(Button.ContentTemplateProperty, "IconButtonContent");
        RefreshCommands();
    }

    internal bool CanEdit => ParametersGrid.IsEnabled;
    internal bool IsCommandRunning { get; private set; }
    internal event EventHandler? CommandStateChanged;

    internal void ConfigureCommands(Func<Task<CanOperationResult>> start, Func<Task<CanOperationResult>> stop,
        Func<(bool CanStart, bool CanStop, string State)> state)
    {
        _start = start;
        _stop = stop;
        _state = state;
        RefreshCommands();
    }

    internal void RefreshCommands()
    {
        var state = _state?.Invoke() ?? (false, false, string.Empty);
        StartChannelButton.IsEnabled = !IsCommandRunning && state.Item1;
        StopChannelButton.IsEnabled = !IsCommandRunning && state.Item2;
        ChannelStateText.Text = state.Item3;
    }

    internal Task<CanOperationResult> StartAsync() => ExecuteAsync(_start, StartChannelButton.IsEnabled);
    internal Task<CanOperationResult> StopAsync() => ExecuteAsync(_stop, StopChannelButton.IsEnabled);
    private async void Start_Click(object sender, RoutedEventArgs e) => await StartAsync();
    private async void Stop_Click(object sender, RoutedEventArgs e) => await StopAsync();

    private async Task<CanOperationResult> ExecuteAsync(Func<Task<CanOperationResult>>? command, bool enabled)
    {
        if (!enabled || command is null || IsCommandRunning)
            return CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy);
        IsCommandRunning = true;
        OperationErrorText.Visibility = Visibility.Collapsed;
        RefreshCommands();
        CommandStateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var result = await command();
            if (!result.Succeeded)
            {
                OperationErrorText.Text = string.IsNullOrWhiteSpace(result.Error?.DiagnosticMessage)
                    ? result.Error?.Code.ToString() ?? CanDeviceErrorCode.InternalError.ToString()
                    : result.Error.DiagnosticMessage;
                OperationErrorText.Visibility = Visibility.Visible;
            }
            return result;
        }
        catch (Exception exception)
        {
            OperationErrorText.Text = exception.Message;
            OperationErrorText.Visibility = Visibility.Visible;
            return CanOperationResult.Failure(CanDeviceErrorCode.InternalError, exception.Message);
        }
        finally
        {
            IsCommandRunning = false;
            RefreshCommands();
            CommandStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void Load(
        ComboBox protocol,
        ComboBox bitrate,
        ComboBox dataBitrate,
        ComboBox mode,
        CheckBox termination,
        TextBox code,
        TextBox mask,
        ComboBox filterMode,
        bool supportsTermination)
    {
        CopyChoice(protocol, ProtocolBox);
        CopyChoice(bitrate, BitrateBox);
        CopyChoice(dataBitrate, DataBitrateBox);
        CopyChoice(mode, ModeBox);
        CopyChoice(filterMode, AcceptanceModeBox);
        TerminationCheckBox.IsChecked = termination.IsChecked == true;
        AcceptanceCodeBox.Text = code.Text;
        AcceptanceMaskBox.Text = mask.Text;
        _supportsCanFd = ProtocolBox.Items.Count > 1;
        _supportsTermination = supportsTermination;
        UpdateCapabilityRows();
        ParametersGrid.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = bitrate });
    }

    internal void ApplyTo(
        ComboBox protocol,
        ComboBox bitrate,
        ComboBox dataBitrate,
        ComboBox mode,
        CheckBox termination,
        TextBox code,
        TextBox mask,
        ComboBox filterMode,
        bool commandApplied = false)
    {
        if (!CanEdit && !commandApplied) return;
        protocol.SelectedValue = ProtocolBox.SelectedValue;
        bitrate.SelectedValue = BitrateBox.SelectedValue;
        dataBitrate.SelectedValue = DataBitrateBox.SelectedValue;
        mode.SelectedValue = ModeBox.SelectedValue;
        termination.IsChecked = _supportsTermination ? TerminationCheckBox.IsChecked : null;
        code.Text = AcceptanceCodeBox.Text;
        mask.Text = AcceptanceMaskBox.Text;
        filterMode.SelectedValue = AcceptanceModeBox.SelectedValue;
    }

    internal CanChannelConfiguration CreateConfiguration(
        int channelIndex,
        CanAcceptanceFilter? acceptanceFilter) =>
        new(
            channelIndex,
            ProtocolBox.SelectedValue is CanProtocolType protocol
                ? protocol
                : CanProtocolType.ClassicCan,
            (int)BitrateBox.SelectedValue,
            ProtocolBox.SelectedValue is CanProtocolType.CanFd
                ? (int?)DataBitrateBox.SelectedValue
                : null,
            (CanChannelMode)ModeBox.SelectedValue,
            acceptanceFilter,
            _supportsTermination ? TerminationCheckBox.IsChecked == true : null);

    private static void CopyChoice(ComboBox source, ComboBox target)
    {
        target.ItemsSource = source.ItemsSource;
        target.DisplayMemberPath = source.DisplayMemberPath;
        target.SelectedValuePath = source.SelectedValuePath;
        target.SelectedValue = source.SelectedValue;
    }

    private void AcceptAll_Click(object sender, RoutedEventArgs e)
    {
        AcceptanceCodeBox.Text = "0x00000000";
        AcceptanceMaskBox.Text = "0xFFFFFFFF";
        AcceptanceModeBox.SelectedValue = CanAcceptanceFilterMode.AllFrameFormats;
    }

    private void Protocol_Changed(object sender, SelectionChangedEventArgs e) =>
        UpdateCapabilityRows();

    private void UpdateCapabilityRows()
    {
        var protocolVisibility = _supportsCanFd ? Visibility.Visible : Visibility.Collapsed;
        ProtocolLabel.Visibility = protocolVisibility;
        ProtocolBox.Visibility = protocolVisibility;

        var dataVisibility = _supportsCanFd &&
            ProtocolBox.SelectedValue is CanProtocolType.CanFd
            ? Visibility.Visible
            : Visibility.Collapsed;
        DataBitrateLabel.Visibility = dataVisibility;
        DataBitrateBox.Visibility = dataVisibility;

        var terminationVisibility = _supportsTermination
            ? Visibility.Visible
            : Visibility.Collapsed;
        TerminationLabel.Visibility = terminationVisibility;
        TerminationCheckBox.Visibility = terminationVisibility;
    }
}
