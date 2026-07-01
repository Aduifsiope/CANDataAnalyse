namespace CanDataAnalyse.App.Localization;

public interface ILocalizationService
{
    AppLanguage CurrentLanguage { get; }

    event EventHandler? CultureChanged;

    string GetString(string key);

    string Format(string key, params object?[] arguments);

    void ChangeLanguage(AppLanguage language);
}
