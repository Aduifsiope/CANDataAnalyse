using System.Globalization;
using System.Windows;

namespace CanDataAnalyse.App.Online;

public partial class OnlineAscRecordingSettingsWindow : Window
{
    public OnlineAscRecordingSettingsWindow(OnlineAscRecordingPreferences preferences)
    {
        Preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        InitializeComponent();
        MinimumFreeBox.Text = preferences.MinimumFreeMegabytes.ToString(CultureInfo.CurrentCulture);
        SizeRotationCheck.IsChecked = preferences.MaximumVolumeMegabytes is not null;
        SizeRotationBox.Text = (preferences.MaximumVolumeMegabytes ?? 1000).ToString(CultureInfo.CurrentCulture);
        TimeRotationCheck.IsChecked = preferences.MaximumVolumeMinutes is not null;
        TimeRotationBox.Text = (preferences.MaximumVolumeMinutes ?? 60).ToString(CultureInfo.CurrentCulture);
    }

    public OnlineAscRecordingPreferences Preferences { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(MinimumFreeBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture,
                out var freeMegabytes) || freeMegabytes < 0 ||
            SizeRotationCheck.IsChecked == true &&
            (!long.TryParse(SizeRotationBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture,
                out var sizeMegabytes) || sizeMegabytes is < 10 or > 20_000) ||
            TimeRotationCheck.IsChecked == true &&
            (!int.TryParse(TimeRotationBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture,
                out var minutes) || minutes is < 1 or > 1_440))
        {
            ShowInvalidSettings();
            return;
        }

        long? maximumMegabytes = null;
        int? maximumMinutes = null;
        if (SizeRotationCheck.IsChecked == true)
            maximumMegabytes = long.Parse(SizeRotationBox.Text, CultureInfo.CurrentCulture);
        if (TimeRotationCheck.IsChecked == true)
            maximumMinutes = int.Parse(TimeRotationBox.Text, CultureInfo.CurrentCulture);

        var preferences = new OnlineAscRecordingPreferences(
            freeMegabytes, maximumMegabytes, maximumMinutes);
        try
        {
            preferences.ToOptions("recording.asc");
        }
        catch (ArgumentException)
        {
            ShowInvalidSettings();
            return;
        }

        Preferences = preferences;
        DialogResult = true;
    }

    private void ShowInvalidSettings() => MessageBox.Show(this,
        Application.Current.TryFindResource("OnlineConsole.Recording.InvalidSettings") as string ??
        "Invalid recording settings.",
        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
}
