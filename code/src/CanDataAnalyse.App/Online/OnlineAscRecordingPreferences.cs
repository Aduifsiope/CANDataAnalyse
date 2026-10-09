using System.IO;
using System.Text.Json;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Online;

public sealed record OnlineAscRecordingPreferences(
    long MinimumFreeMegabytes = 1000,
    long? MaximumVolumeMegabytes = 1000,
    int? MaximumVolumeMinutes = 60)
{
    private const long BytesPerMegabyte = 1_000_000;

    public OnlineAscRecordingOptions ToOptions(string path)
    {
        if (MinimumFreeMegabytes is < 0 or > long.MaxValue / BytesPerMegabyte ||
            MaximumVolumeMegabytes is < 10 or > 20_000 ||
            MaximumVolumeMinutes is < 1 or > 1_440)
            throw new ArgumentException("Invalid ASC recording preferences.", nameof(OnlineAscRecordingPreferences));

        var options = new OnlineAscRecordingOptions(
            path,
            MinimumFreeMegabytes * BytesPerMegabyte,
            MaximumVolumeMegabytes * BytesPerMegabyte,
            MaximumVolumeMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            EnableTimeRotation: MaximumVolumeMinutes is not null);
        options.Validate();
        return options;
    }
}

public sealed class OnlineAscRecordingPreferenceStore
{
    private readonly string _path;

    public OnlineAscRecordingPreferenceStore(string? directory = null)
    {
        directory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CanDataAnalyse");
        _path = Path.Combine(directory, "recording-settings.json");
    }

    public OnlineAscRecordingPreferences Load()
    {
        if (!File.Exists(_path)) return new OnlineAscRecordingPreferences();
        try
        {
            var preferences = JsonSerializer.Deserialize<OnlineAscRecordingPreferences>(File.ReadAllText(_path));
            preferences?.ToOptions("recording.asc");
            return preferences ?? new OnlineAscRecordingPreferences();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                   JsonException or ArgumentException)
        {
            return new OnlineAscRecordingPreferences();
        }
    }

    public void Save(OnlineAscRecordingPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.ToOptions("recording.asc");
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
