using System.Globalization;
using System.IO;
using System.Windows;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Tests.Localization;

public sealed class LocalizationServiceTests
{
    private CultureInfo? _originalCurrentUiCulture;
    private CultureInfo? _originalDefaultThreadCurrentUiCulture;
    private string _testDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        _originalCurrentUiCulture = CultureInfo.CurrentUICulture;
        _originalDefaultThreadCurrentUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        _testDirectory = Path.Combine(
            Path.GetTempPath(),
            "CanDataAnalyse.App.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        CultureInfo.CurrentUICulture = _originalCurrentUiCulture!;
        CultureInfo.DefaultThreadCurrentUICulture = _originalDefaultThreadCurrentUiCulture;
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    [Test]
    public void SwitchingLanguageReplacesOnlyLocalizationDictionaryAndRaisesOneEvent()
    {
        var applicationResources = new ResourceDictionary();
        var unrelated = new ResourceDictionary { ["Unrelated"] = "keep" };
        applicationResources.MergedDictionaries.Add(unrelated);
        var service = CreateService(applicationResources, AppLanguage.SimplifiedChinese);
        var eventCount = 0;
        service.CultureChanged += (_, _) => eventCount++;

        service.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(service.CurrentLanguage, Is.EqualTo(AppLanguage.English));
            Assert.That(service.GetString(LocalizationKeys.AppTitle), Is.EqualTo("CAN Data Analysis"));
            Assert.That(applicationResources.MergedDictionaries, Does.Contain(unrelated));
            Assert.That(applicationResources.MergedDictionaries, Has.Count.EqualTo(2));
            Assert.That(eventCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void SwitchingToCurrentLanguageDoesNotRaiseEvent()
    {
        var service = CreateService(new ResourceDictionary(), AppLanguage.English);
        var eventCount = 0;
        service.CultureChanged += (_, _) => eventCount++;

        service.ChangeLanguage(AppLanguage.English);

        Assert.That(eventCount, Is.Zero);
    }

    [Test]
    public void SwitchingLanguageUpdatesCurrentAndDefaultThreadUiCulture()
    {
        var service = CreateService(new ResourceDictionary(), AppLanguage.SimplifiedChinese);

        service.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(CultureInfo.CurrentUICulture.Name, Is.EqualTo("en-US"));
            Assert.That(CultureInfo.DefaultThreadCurrentUICulture?.Name, Is.EqualTo("en-US"));
        });
    }

    [Test]
    public void MissingOrNonStringResourceReturnsVisiblePlaceholder()
    {
        var service = CreateService(
            new ResourceDictionary(),
            AppLanguage.SimplifiedChinese,
            dictionary =>
            {
                dictionary["NonString"] = 42;
            });

        Assert.Multiple(() =>
        {
            Assert.That(service.GetString("Missing.Key"), Is.EqualTo("[Missing:Missing.Key]"));
            Assert.That(service.GetString("NonString"), Is.EqualTo("[Missing:NonString]"));
        });
    }

    [Test]
    public void FormatUsesInvariantCultureAndRejectsInvalidFormat()
    {
        var service = CreateService(
            new ResourceDictionary(),
            AppLanguage.English,
            dictionary =>
            {
                dictionary["Number"] = "{0:0.0}";
                dictionary["Invalid"] = "{0";
            });

        Assert.Multiple(() =>
        {
            Assert.That(service.Format("Number", 1.5), Is.EqualTo("1.5"));
            Assert.Throws<FormatException>(() => service.Format("Invalid", 1));
        });
    }

    [Test]
    public void FailedTargetLoadDoesNotChangeLanguageDictionaryCultureOrRaiseEvent()
    {
        var applicationResources = new ResourceDictionary();
        var service = new LocalizationService(
            applicationResources,
            AppLanguage.SimplifiedChinese,
            language => language == AppLanguage.English
                ? throw new InvalidOperationException("load failed")
                : CreateDictionary(language));
        var eventCount = 0;
        service.CultureChanged += (_, _) => eventCount++;

        Assert.Throws<InvalidOperationException>(() => service.ChangeLanguage(AppLanguage.English));

        Assert.Multiple(() =>
        {
            Assert.That(service.CurrentLanguage, Is.EqualTo(AppLanguage.SimplifiedChinese));
            Assert.That(service.GetString(LocalizationKeys.AppTitle), Is.EqualTo("CAN 数据分析"));
            Assert.That(CultureInfo.CurrentUICulture.Name, Is.EqualTo("zh-CN"));
            Assert.That(applicationResources.MergedDictionaries, Has.Count.EqualTo(1));
            Assert.That(eventCount, Is.Zero);
        });
    }

    [Test]
    public void RuntimeChangeLanguagePersistsPreference()
    {
        var service = CreateService(new ResourceDictionary(), AppLanguage.SimplifiedChinese);
        var store = new LanguagePreferenceStore(_testDirectory);
        LocalizationRuntime.Initialize(service, store);

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(LocalizationRuntime.Current, Is.SameAs(service));
            Assert.That(service.CurrentLanguage, Is.EqualTo(AppLanguage.English));
            Assert.That(store.Load(), Is.EqualTo("en-US"));
        });
    }

    [Test]
    public void RuntimeSaveFailureDoesNotRollBackChangedLanguage()
    {
        var service = CreateService(new ResourceDictionary(), AppLanguage.SimplifiedChinese);
        var fileInsteadOfDirectory = Path.Combine(_testDirectory, "not-a-directory");
        File.WriteAllText(fileInsteadOfDirectory, "occupied");
        LocalizationRuntime.Initialize(service, new LanguagePreferenceStore(fileInsteadOfDirectory));

        Assert.Throws<DirectoryNotFoundException>(
            () => LocalizationRuntime.ChangeLanguage(AppLanguage.English));

        Assert.That(service.CurrentLanguage, Is.EqualTo(AppLanguage.English));
    }

    [Test]
    public void RuntimeCanBeReinitializedBetweenTests()
    {
        var first = CreateService(new ResourceDictionary(), AppLanguage.SimplifiedChinese);
        var second = CreateService(new ResourceDictionary(), AppLanguage.English);

        LocalizationRuntime.Initialize(first);
        LocalizationRuntime.Initialize(second);

        Assert.That(LocalizationRuntime.Current, Is.SameAs(second));
    }

    private static LocalizationService CreateService(
        ResourceDictionary applicationResources,
        AppLanguage initialLanguage,
        Action<ResourceDictionary>? customize = null)
    {
        return new LocalizationService(
            applicationResources,
            initialLanguage,
            language =>
            {
                var dictionary = CreateDictionary(language);
                customize?.Invoke(dictionary);
                return dictionary;
            });
    }

    private static ResourceDictionary CreateDictionary(AppLanguage language)
    {
        return new ResourceDictionary
        {
            [LocalizationKeys.AppTitle] = language == AppLanguage.English
                ? "CAN Data Analysis"
                : "CAN 数据分析",
            [LocalizationKeys.MainLanguageButton] = language == AppLanguage.English
                ? "Language"
                : "语言",
            [LocalizationKeys.LanguageChinese] = "简体中文",
            [LocalizationKeys.LanguageEnglish] = "English",
            [LocalizationKeys.DialogErrorTitle] = language == AppLanguage.English ? "Error" : "错误",
            [LocalizationKeys.DialogWarningTitle] = language == AppLanguage.English ? "Warning" : "警告",
            [LocalizationKeys.CommonCancel] = language == AppLanguage.English ? "Cancel" : "取消",
            [LocalizationKeys.FollowAddedLines] = language == AppLanguage.English
                ? "Added {0} lines"
                : "新增 {0} 行"
        };
    }
}
