using System.Globalization;
using System.Windows.Controls;

namespace CanDataAnalyse.App.Online;

public partial class OnlineRecordingSettingsPanel : UserControl
{
    public OnlineRecordingSettingsPanel() => InitializeComponent();

    internal void Load(OnlineAscRecordingPreferences preferences)
    {
        MinimumFreeBox.Text = preferences.MinimumFreeMegabytes.ToString(CultureInfo.CurrentCulture);
        SizeRotationCheck.IsChecked = preferences.MaximumVolumeMegabytes is not null;
        SizeRotationBox.Text = (preferences.MaximumVolumeMegabytes ?? 1000).ToString(CultureInfo.CurrentCulture);
        TimeRotationCheck.IsChecked = preferences.MaximumVolumeMinutes is not null;
        TimeRotationBox.Text = (preferences.MaximumVolumeMinutes ?? 60).ToString(CultureInfo.CurrentCulture);
    }

    internal bool TryRead(out OnlineAscRecordingPreferences? preferences)
    {
        preferences = null;
        if (!long.TryParse(MinimumFreeBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var free)) return false;
        long? size = null;
        int? minutes = null;
        if (SizeRotationCheck.IsChecked == true)
        {
            if (!long.TryParse(SizeRotationBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed)) return false;
            size = parsed;
        }
        if (TimeRotationCheck.IsChecked == true)
        {
            if (!int.TryParse(TimeRotationBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed)) return false;
            minutes = parsed;
        }
        var candidate = new OnlineAscRecordingPreferences(free, size, minutes);
        try { candidate.ToOptions("recording.asc"); }
        catch (ArgumentException) { return false; }
        preferences = candidate;
        return true;
    }
}
