using System.Globalization;
using System.IO;
using System.Windows;

namespace CanDataAnalyse.App.Localization;

public sealed class LocalizationService : ILocalizationService
{
    private readonly ResourceDictionary _applicationResources;
    private readonly Func<AppLanguage, ResourceDictionary> _dictionaryFactory;
    private ResourceDictionary _currentDictionary;

    public LocalizationService(
        ResourceDictionary applicationResources,
        AppLanguage initialLanguage,
        Func<AppLanguage, ResourceDictionary>? dictionaryFactory = null)
    {
        _applicationResources = applicationResources
            ?? throw new ArgumentNullException(nameof(applicationResources));
        _dictionaryFactory = dictionaryFactory ?? LoadPackDictionary;

        _currentDictionary = LoadAndValidate(initialLanguage);
        _applicationResources.MergedDictionaries.Add(_currentDictionary);
        CurrentLanguage = initialLanguage;
        ApplyCulture(initialLanguage);
    }

    public AppLanguage CurrentLanguage { get; private set; }

    public event EventHandler? CultureChanged;

    public string GetString(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        return _currentDictionary[key] is string value && !string.IsNullOrEmpty(value)
            ? value
            : $"[Missing:{key}]";
    }

    public string Format(string key, params object?[] arguments)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            GetString(key),
            arguments);
    }

    public void ChangeLanguage(AppLanguage language)
    {
        if (language == CurrentLanguage)
        {
            return;
        }

        var targetDictionary = LoadAndValidate(language);

        var oldDictionaryIndex = _applicationResources.MergedDictionaries.IndexOf(_currentDictionary);
        if (oldDictionaryIndex >= 0)
        {
            _applicationResources.MergedDictionaries[oldDictionaryIndex] = targetDictionary;
        }
        else
        {
            _applicationResources.MergedDictionaries.Add(targetDictionary);
        }

        _currentDictionary = targetDictionary;
        CurrentLanguage = language;
        ApplyCulture(language);
        CultureChanged?.Invoke(this, EventArgs.Empty);
    }

    private ResourceDictionary LoadAndValidate(AppLanguage language)
    {
        var dictionary = _dictionaryFactory(language)
            ?? throw new InvalidOperationException("The localization dictionary factory returned null.");

        foreach (var key in LocalizationKeys.All)
        {
            if (dictionary[key] is not string value || string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidDataException(
                    $"Localization resource '{key}' is missing or empty for '{language.ToCultureName()}'.");
            }
        }

        return dictionary;
    }

    private static ResourceDictionary LoadPackDictionary(AppLanguage language)
    {
        return new ResourceDictionary
        {
            Source = new Uri(
                $"/CanDataAnalyse.App;component/Resources/Localization/Strings.{language.ToCultureName()}.xaml",
                UriKind.Relative)
        };
    }

    private static void ApplyCulture(AppLanguage language)
    {
        var culture = CultureInfo.GetCultureInfo(language.ToCultureName());
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }
}
