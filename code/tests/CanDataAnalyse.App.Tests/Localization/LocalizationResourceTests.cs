using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Tests.Localization;

public sealed class LocalizationResourceTests
{
    [Test]
    public void ChineseAndEnglishResourcesHaveMatchingNonEmptyKeys()
    {
        var chinese = LoadResources("Strings.zh-CN.xaml");
        var english = LoadResources("Strings.en-US.xaml");

        Assert.Multiple(() =>
        {
            Assert.That(chinese.Keys, Is.EquivalentTo(english.Keys));
            Assert.That(chinese.Values, Has.All.Not.Empty);
            Assert.That(english.Values, Has.All.Not.Empty);
        });
    }

    [Test]
    public void InitialResourcesContainRequiredKeys()
    {
        var chinese = LoadResources("Strings.zh-CN.xaml");
        var english = LoadResources("Strings.en-US.xaml");

        Assert.Multiple(() =>
        {
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.AppTitle));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.MainLanguageButton));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.LanguageChinese));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.LanguageEnglish));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.DialogErrorTitle));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.DialogWarningTitle));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.CommonCancel));
            Assert.That(chinese.Keys, Does.Contain(LocalizationKeys.FollowAddedLines));
            Assert.That(english.Keys, Is.EquivalentTo(chinese.Keys));
        });
    }

    [Test]
    public void ResourcePlaceholdersMatchAndCanBeFormatted()
    {
        var chinese = LoadResources("Strings.zh-CN.xaml");
        var english = LoadResources("Strings.en-US.xaml");

        foreach (var key in chinese.Keys)
        {
            Assert.That(
                ExtractPlaceholders(chinese[key]),
                Is.EquivalentTo(ExtractPlaceholders(english[key])),
                key);

            var argumentCount = ExtractPlaceholders(chinese[key])
                .Select(int.Parse)
                .DefaultIfEmpty(-1)
                .Max() + 1;
            var arguments = Enumerable.Range(0, argumentCount).Cast<object>().ToArray();

            Assert.DoesNotThrow(() => string.Format(CultureInfo.InvariantCulture, chinese[key], arguments), key);
            Assert.DoesNotThrow(() => string.Format(CultureInfo.InvariantCulture, english[key], arguments), key);
        }
    }

    [Test]
    public void FollowAddedLinesUsesApprovedTranslations()
    {
        var chinese = LoadResources("Strings.zh-CN.xaml");
        var english = LoadResources("Strings.en-US.xaml");

        Assert.Multiple(() =>
        {
            Assert.That(chinese[LocalizationKeys.FollowAddedLines], Is.EqualTo("新增 {0} 行"));
            Assert.That(english[LocalizationKeys.FollowAddedLines], Is.EqualTo("Added {0} lines"));
        });
    }

    private static Dictionary<string, string> LoadResources(string fileName)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var path = Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App",
            "Resources",
            "Localization",
            fileName);
        var document = XDocument.Load(path);

        return document.Root!
            .Elements()
            .ToDictionary(
                element => element.Attribute(x + "Key")!.Value,
                element => element.Value);
    }

    private static string[] ExtractPlaceholders(string value)
    {
        return Regex.Matches(value, @"\{(\d+)(?:[^}]*)\}")
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .Order()
            .ToArray();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
                && Directory.Exists(Path.Combine(directory.FullName, "code")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
