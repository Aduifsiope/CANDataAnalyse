namespace CanDataAnalyse.App.Localization;

public static class LocalizationKeys
{
    public const string AppTitle = "App.Title";
    public const string MainLanguageButton = "Main.LanguageButton";
    public const string LanguageChinese = "Language.Chinese";
    public const string LanguageEnglish = "Language.English";
    public const string DialogErrorTitle = "Dialog.ErrorTitle";
    public const string DialogWarningTitle = "Dialog.WarningTitle";
    public const string CommonCancel = "Common.Cancel";
    public const string FollowAddedLines = "Follow.AddedLines";

    public static IReadOnlyList<string> All { get; } =
    [
        AppTitle,
        MainLanguageButton,
        LanguageChinese,
        LanguageEnglish,
        DialogErrorTitle,
        DialogWarningTitle,
        CommonCancel,
        FollowAddedLines
    ];
}
