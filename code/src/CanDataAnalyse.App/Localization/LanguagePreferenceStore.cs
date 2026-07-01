using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CanDataAnalyse.App.Localization;

public sealed class LanguagePreferenceStore
{
    private const string SettingsFileName = "settings.json";
    private const string TemporarySettingsFileName = "settings.json.tmp";
    private readonly string _settingsPath;
    private readonly string _temporarySettingsPath;

    public LanguagePreferenceStore(string applicationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);

        _settingsPath = Path.Combine(applicationDirectory, SettingsFileName);
        _temporarySettingsPath = Path.Combine(applicationDirectory, TemporarySettingsFileName);
    }

    public string? Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return null;
            }

            var settings = JsonNode.Parse(File.ReadAllText(_settingsPath)) as JsonObject;
            var value = settings?["language"]?.GetValue<string>();
            return AppLanguageExtensions.TryParse(value, out var language)
                ? language.ToCultureName()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(AppLanguage language)
    {
        var settings = LoadSettingsForUpdate();
        settings["language"] = language.ToCultureName();

        File.WriteAllText(
            _temporarySettingsPath,
            settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(_temporarySettingsPath, _settingsPath, overwrite: true);
    }

    private JsonObject LoadSettingsForUpdate()
    {
        if (!File.Exists(_settingsPath))
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(File.ReadAllText(_settingsPath)) as JsonObject
                ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }
}
