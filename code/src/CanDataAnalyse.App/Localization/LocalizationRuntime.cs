namespace CanDataAnalyse.App.Localization;

public static class LocalizationRuntime
{
    private static ILocalizationService? _current;
    private static LanguagePreferenceStore? _preferenceStore;

    public static ILocalizationService Current =>
        _current ?? throw new InvalidOperationException("LocalizationRuntime has not been initialized.");

    public static bool IsInitialized => _current is not null;

    public static void Initialize(
        ILocalizationService service,
        LanguagePreferenceStore? store = null)
    {
        _current = service ?? throw new ArgumentNullException(nameof(service));
        _preferenceStore = store;
    }

    public static void ChangeLanguage(AppLanguage language)
    {
        Current.ChangeLanguage(language);
        _preferenceStore?.Save(language);
    }

    public static string GetStringOrFallback(
        string key,
        string fallback,
        ILocalizationService? service = null)
    {
        service ??= _current;
        if (service is null)
        {
            return fallback;
        }

        var value = service.GetString(key);
        return value.StartsWith("[Missing:", StringComparison.Ordinal)
            ? fallback
            : value;
    }

    public static string FormatOrFallback(
        string key,
        string fallback,
        object?[] arguments,
        ILocalizationService? service = null)
    {
        var format = GetStringOrFallback(key, fallback, service);
        return string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            format,
            arguments);
    }
}
