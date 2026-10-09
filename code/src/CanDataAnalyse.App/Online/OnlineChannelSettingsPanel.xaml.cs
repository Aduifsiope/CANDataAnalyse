using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.Online;

public partial class OnlineChannelSettingsPanel : UserControl
{
    private Func<Task<CanOperationResult>>? _start;
    private Func<Task<CanOperationResult>>? _stop;
    private Func<(bool CanStart, bool CanStop, string State)>? _state;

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

    internal void Load(ComboBox bitrate, ComboBox mode, TextBox code, TextBox mask, ComboBox filterMode)
    {
        CopyChoice(bitrate, BitrateBox);
        CopyChoice(mode, ModeBox);
        CopyChoice(filterMode, AcceptanceModeBox);
        AcceptanceCodeBox.Text = code.Text;
        AcceptanceMaskBox.Text = mask.Text;
        ParametersGrid.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = bitrate });
    }

    internal void ApplyTo(ComboBox bitrate, ComboBox mode, TextBox code, TextBox mask, ComboBox filterMode,
        bool commandApplied = false)
    {
        if (!CanEdit && !commandApplied) return;
        bitrate.SelectedValue = BitrateBox.SelectedValue;
        mode.SelectedValue = ModeBox.SelectedValue;
        code.Text = AcceptanceCodeBox.Text;
        mask.Text = AcceptanceMaskBox.Text;
        filterMode.SelectedValue = AcceptanceModeBox.SelectedValue;
    }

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
}
