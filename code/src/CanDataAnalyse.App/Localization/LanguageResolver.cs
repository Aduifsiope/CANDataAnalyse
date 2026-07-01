using System.Globalization;

namespace CanDataAnalyse.App.Localization;

public static class LanguageResolver
{
    public static AppLanguage Resolve(string? saved, CultureInfo systemCulture)
    {
        ArgumentNullException.ThrowIfNull(systemCulture);

        if (AppLanguageExtensions.TryParse(saved, out var savedLanguage))
        {
            return savedLanguage;
        }

        return string.Equals(
            systemCulture.Name,
            AppLanguage.English.ToCultureName(),
            StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.SimplifiedChinese;
    }
}
