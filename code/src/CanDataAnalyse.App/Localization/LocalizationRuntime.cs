namespace CanDataAnalyse.App.Localization;

public static class LocalizationRuntime
{
    private static ILocalizationService? _current;
    private static LanguagePreferenceStore? _preferenceStore;

    public static ILocalizationService Current =>
        _current ?? throw new InvalidOperationException("LocalizationRuntime has not been initialized.");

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
}
