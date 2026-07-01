namespace CanDataAnalyse.App.Localization;

public enum AppLanguage
{
    SimplifiedChinese,
    English
}

public static class AppLanguageExtensions
{
    public static string ToCultureName(this AppLanguage language)
    {
        return language switch
        {
            AppLanguage.SimplifiedChinese => "zh-CN",
            AppLanguage.English => "en-US",
            _ => throw new ArgumentOutOfRangeException(nameof(language), language, null)
        };
    }

    public static bool TryParse(string? value, out AppLanguage language)
    {
        if (string.Equals(value, "zh-CN", StringComparison.OrdinalIgnoreCase))
        {
            language = AppLanguage.SimplifiedChinese;
            return true;
        }

        if (string.Equals(value, "en-US", StringComparison.OrdinalIgnoreCase))
        {
            language = AppLanguage.English;
            return true;
        }

        language = default;
        return false;
    }
}
