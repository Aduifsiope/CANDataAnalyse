using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CanDataAnalyse.App.Tests.Localization;

public sealed class HardcodedUiTextTests
{
    private static readonly HashSet<string> LocalizedAttributeNames =
    [
        "Title",
        "Content",
        "Text",
        "ToolTip",
        "Header"
    ];

    private static readonly HashSet<string> AllowedEndonyms =
    [
        "简体中文",
        "English"
    ];

    [Test]
    public void XamlContainsNoUnlocalizedChineseUiAttributes()
    {
        var appDirectory = AppSourceDirectory();
        var violations = Directory
            .EnumerateFiles(appDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains(
                $"{Path.DirectorySeparatorChar}Resources{Path.DirectorySeparatorChar}Localization",
                StringComparison.OrdinalIgnoreCase))
            .SelectMany(FindXamlViolations)
            .ToArray();

        Assert.That(violations, Is.Empty);
    }

    [Test]
    public void CodeBehindContainsNoDirectChineseUiAssignments()
    {
        var directAssignment = new Regex(
            @"\.(?:Text|Content|Title|Filter)\s*=\s*\$?""[^""\r\n]*[\p{IsCJKUnifiedIdeographs}]",
            RegexOptions.Compiled);
        var directMessageBox = new Regex(
            @"MessageBox\.Show\([^\r\n]*""[^""\r\n]*[\p{IsCJKUnifiedIdeographs}]",
            RegexOptions.Compiled);
        var violations = Directory
            .EnumerateFiles(AppSourceDirectory(), "*.cs", SearchOption.AllDirectories)
            .SelectMany(path => File.ReadLines(path)
                .Select((line, index) => (line, index))
                .Where(item =>
                    directAssignment.IsMatch(item.line) ||
                    directMessageBox.IsMatch(item.line))
                .Select(item => $"{path}:{item.index + 1}: {item.line.Trim()}"))
            .ToArray();

        Assert.That(violations, Is.Empty);
    }

    private static IEnumerable<string> FindXamlViolations(string path)
    {
        var document = XDocument.Load(path, LoadOptions.SetLineInfo);
        foreach (var attribute in document
                     .Descendants()
                     .Attributes()
                     .Where(attribute =>
                         LocalizedAttributeNames.Contains(attribute.Name.LocalName) &&
                         ContainsChinese(attribute.Value) &&
                         !AllowedEndonyms.Contains(attribute.Value)))
        {
            var lineInfo = (IXmlLineInfo)attribute;
            yield return $"{path}:{lineInfo.LineNumber}: {attribute.Name.LocalName}=\"{attribute.Value}\"";
        }
    }

    private static bool ContainsChinese(string value) =>
        value.Any(character => character is >= '\u4e00' and <= '\u9fff');

    private static string AppSourceDirectory() =>
        Path.Combine(
            FindRepositoryRoot(),
            "code",
            "src",
            "CanDataAnalyse.App");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                Directory.Exists(Path.Combine(directory.FullName, "code")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
