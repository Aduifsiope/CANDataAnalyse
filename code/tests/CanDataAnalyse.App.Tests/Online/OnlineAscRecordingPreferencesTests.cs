using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Online;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineAscRecordingPreferencesTests
{
    [Test]
    public void SettingsRoundTripKeepsIndependentRotationControls()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"asc-settings-{Guid.NewGuid():N}");
        try
        {
            var store = new OnlineAscRecordingPreferenceStore(directory);
            Assert.That(store.Load(), Is.EqualTo(new OnlineAscRecordingPreferences()));

            var settings = new OnlineAscRecordingPreferences(250, null, 15);
            store.Save(settings);
            Assert.That(new OnlineAscRecordingPreferenceStore(directory).Load(), Is.EqualTo(settings));
            var options = settings.ToOptions("capture.asc");
            Assert.Multiple(() =>
            {
                Assert.That(options.MinimumFreeBytes, Is.EqualTo(250_000_000));
                Assert.That(options.MaximumVolumeBytes, Is.Null);
                Assert.That(options.EffectiveMaximumVolumeDuration, Is.EqualTo(TimeSpan.FromMinutes(15)));
            });

            settings = new OnlineAscRecordingPreferences(0, 10, null);
            store.Save(settings);
            options = store.Load().ToOptions("capture.asc");
            Assert.Multiple(() =>
            {
                Assert.That(options.MinimumFreeBytes, Is.Zero);
                Assert.That(options.MaximumVolumeBytes, Is.EqualTo(10_000_000));
                Assert.That(options.EffectiveMaximumVolumeDuration, Is.Null);
            });
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void InvalidStoredSettingsFallBackToDefaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"asc-settings-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "recording-settings.json"),
                "{\"MinimumFreeMegabytes\": -1}");
            var store = new OnlineAscRecordingPreferenceStore(directory);
            Assert.That(store.Load(), Is.EqualTo(new OnlineAscRecordingPreferences()));
            Assert.That(() => store.Save(new OnlineAscRecordingPreferences(
                MaximumVolumeMegabytes: 9)), Throws.ArgumentException);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void SettingsWindowShowsPersistedValues()
    {
        var application = Application.Current ?? new Application();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new OnlineAscRecordingSettingsWindow(
            new OnlineAscRecordingPreferences(500, null, 90));
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(((TextBox)window.FindName("MinimumFreeBox")).Text, Is.EqualTo("500"));
                Assert.That(((CheckBox)window.FindName("SizeRotationCheck")).IsChecked, Is.False);
                Assert.That(((CheckBox)window.FindName("TimeRotationCheck")).IsChecked, Is.True);
                Assert.That(((TextBox)window.FindName("TimeRotationBox")).Text, Is.EqualTo("90"));
            });
        }
        finally
        {
            window.Close();
        }
    }
}
