using System.Globalization;
using System.Windows;

namespace CanDataAnalyse.App.Online;

internal enum OnlineHistorySetting { ChartDuration, StreamCapacity }

public partial class OnlineHistorySettingsWindow : Window
{
    private readonly OnlineHistorySetting _setting;
    internal OnlineHistorySettingsWindow(OnlineHistorySetting setting, int value)
    {
        _setting = setting;
        Value = value;
        InitializeComponent();
        var chart = setting == OnlineHistorySetting.ChartDuration;
        SetResourceReference(TitleProperty, chart ? "Main.Settings" : "OnlineConsole.Settings");
        SettingLabel.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
            chart ? "Online.Chart.HistoryMinutes" : "OnlineConsole.Field.HistoryLimit");
        ValueBox.Text = value.ToString(CultureInfo.InvariantCulture);
        Can1Panel.CommandStateChanged += (_, _) => RefreshChannelCommands();
        Can2Panel.CommandStateChanged += (_, _) => RefreshChannelCommands();
    }

    internal int Value { get; private set; }
    internal OnlineAscRecordingPreferences? RecordingPreferences { get; private set; }
    internal OnlineChannelSettingsPanel FirstChannel => Can1Panel;
    internal OnlineChannelSettingsPanel SecondChannel => Can2Panel;
    internal Func<bool>? ValidateChannels { get; set; }
    internal bool HasChannelOperation => Can1Panel.IsCommandRunning || Can2Panel.IsCommandRunning;

    internal void RefreshChannelCommands()
    {
        Can1Panel.RefreshCommands();
        Can2Panel.RefreshCommands();
        SaveSettingsButton.IsEnabled = !HasChannelOperation;
        CancelSettingsButton.IsEnabled = !HasChannelOperation;
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (HasChannelOperation) e.Cancel = true;
    }

    internal void ShowChannels(int count)
    {
        ChannelsTab.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Can1Section.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Can2Section.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (count > 0)
        {
            SettingsTabs.SelectedItem = ChannelsTab;
        }
    }

    internal void ConfigureRecording(OnlineAscRecordingPreferences preferences, bool editable)
    {
        RecordingPreferences = preferences;
        RecordingPanel.Load(preferences);
        RecordingPanel.IsEnabled = editable;
        RecordingTab.Visibility = Visibility.Visible;
    }

    internal bool ValidateValue()
    {
        if (HasChannelOperation) return false;
        var chart = _setting == OnlineHistorySetting.ChartDuration;
        if (!int.TryParse(ValueBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value < (chart ? 1 : OnlineCanDisplayModel.MinimumCapacity) ||
            value > (chart ? 240 : OnlineCanDisplayModel.MaximumCapacity))
        {
            ErrorText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
                chart ? "Online.Chart.HistoryInvalid" : "OnlineConsole.History.InvalidLimit");
            ErrorText.Visibility = Visibility.Visible;
            return false;
        }
        if (ValidateChannels?.Invoke() == false)
        {
            ErrorText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
                "OnlineConsole.Validation.FilterHex");
            ErrorText.Visibility = Visibility.Visible;
            return false;
        }
        if (RecordingPreferences is not null && RecordingPanel.IsEnabled)
        {
            if (!RecordingPanel.TryRead(out var preferences))
            {
                ErrorText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
                    "OnlineConsole.Recording.InvalidSettings");
                ErrorText.Visibility = Visibility.Visible;
                return false;
            }
            RecordingPreferences = preferences;
        }
        Value = value;
        ErrorText.Visibility = Visibility.Collapsed;
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ValidateValue()) DialogResult = true;
    }
}
