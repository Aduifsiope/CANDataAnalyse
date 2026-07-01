using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Tests.Localization;

public sealed class LanguagePreferenceStoreTests
{
    private string _testDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        _testDirectory = Path.Combine(
            Path.GetTempPath(),
            "CanDataAnalyse.App.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    [Test]
    public void SavedLanguageTakesPriorityOverSystemLanguage()
    {
        var result = LanguageResolver.Resolve("en-US", CultureInfo.GetCultureInfo("zh-CN"));

        Assert.That(result, Is.EqualTo(AppLanguage.English));
    }

    [Test]
    public void EnglishSystemLanguageSelectsEnglish()
    {
        var result = LanguageResolver.Resolve(null, CultureInfo.GetCultureInfo("en-US"));

        Assert.That(result, Is.EqualTo(AppLanguage.English));
    }

    [TestCase("en-GB")]
    [TestCase("fr-FR")]
    [TestCase("zh-TW")]
    public void UnsupportedSystemLanguageFallsBackToSimplifiedChinese(string cultureName)
    {
        var result = LanguageResolver.Resolve(null, CultureInfo.GetCultureInfo(cultureName));

        Assert.That(result, Is.EqualTo(AppLanguage.SimplifiedChinese));
    }

    [TestCase("ZH-cn", AppLanguage.SimplifiedChinese)]
    [TestCase("EN-us", AppLanguage.English)]
    public void LanguageCodesAreParsedCaseInsensitively(string value, AppLanguage expected)
    {
        var parsed = AppLanguageExtensions.TryParse(value, out var language);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(language, Is.EqualTo(expected));
            Assert.That(language.ToCultureName(), Is.EqualTo(expected == AppLanguage.English ? "en-US" : "zh-CN"));
        });
    }

    [Test]
    public void MissingSettingsReturnsNull()
    {
        var store = new LanguagePreferenceStore(_testDirectory);

        Assert.That(store.Load(), Is.Null);
    }

    [TestCase("{ invalid json")]
    [TestCase("{}")]
    [TestCase("""{"language":"de-DE"}""")]
    [TestCase("""{"language":42}""")]
    public void InvalidSettingsReturnNull(string json)
    {
        File.WriteAllText(Path.Combine(_testDirectory, "settings.json"), json);
        var store = new LanguagePreferenceStore(_testDirectory);

        Assert.That(store.Load(), Is.Null);
    }

    [Test]
    public void SavedLanguageCanBeLoaded()
    {
        var store = new LanguagePreferenceStore(_testDirectory);

        store.Save(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(store.Load(), Is.EqualTo("en-US"));
            Assert.That(File.Exists(Path.Combine(_testDirectory, "settings.json.tmp")), Is.False);
        });
    }

    [Test]
    public void SavePreservesOtherRootSettings()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        File.WriteAllText(
            settingsPath,
            """{"theme":"dark","chart":{"lineWidth":2},"language":"zh-CN"}""");
        var store = new LanguagePreferenceStore(_testDirectory);

        store.Save(AppLanguage.English);

        var settings = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        Assert.Multiple(() =>
        {
            Assert.That(settings["language"]!.GetValue<string>(), Is.EqualTo("en-US"));
            Assert.That(settings["theme"]!.GetValue<string>(), Is.EqualTo("dark"));
            Assert.That(settings["chart"]!["lineWidth"]!.GetValue<int>(), Is.EqualTo(2));
        });
    }

    [Test]
    public void RepeatedSaveReplacesPreviousLanguage()
    {
        var store = new LanguagePreferenceStore(_testDirectory);
        store.Save(AppLanguage.English);

        store.Save(AppLanguage.SimplifiedChinese);

        Assert.That(store.Load(), Is.EqualTo("zh-CN"));
    }
}
