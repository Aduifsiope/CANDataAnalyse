using System.IO;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.CsvTemplates;

public sealed class CsvTemplateLibraryTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "CanDataAnalyse.Tests",
            Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Test]
    public void DefaultDirectoryIsTemplatesUnderApplicationRoot()
    {
        Assert.That(
            CsvTemplateLibrary.DefaultDirectory,
            Is.EqualTo(Path.Combine(AppContext.BaseDirectory, "Templates")));
    }

    [Test]
    public void DiscoverCreatesDirectoryAndReturnsValidAndInvalidTopLevelTemplates()
    {
        var library = new CsvTemplateLibrary(_directory);
        library.EnsureDirectory();
        new CsvTemplateSerializer().Save(
            Path.Combine(_directory, "valid.cantemplate"),
            CsvTemplate.CreateCurrentSampleTemplate());
        File.WriteAllText(
            Path.Combine(_directory, "invalid.cantemplate"),
            "{ invalid json");
        var nested = Directory.CreateDirectory(Path.Combine(_directory, "Nested"));
        new CsvTemplateSerializer().Save(
            Path.Combine(nested.FullName, "nested.cantemplate"),
            CsvTemplate.CreateCurrentSampleTemplate());

        var entries = library.Discover();

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(_directory), Is.True);
            Assert.That(entries, Has.Count.EqualTo(2));
            Assert.That(entries.Single(item => item.FileName == "valid.cantemplate").IsValid, Is.True);
            Assert.That(entries.Single(item => item.FileName == "invalid.cantemplate").IsValid, Is.False);
        });
    }

    [Test]
    public void BuildSavePathKeepsTemplateInsideLibraryDirectory()
    {
        var library = new CsvTemplateLibrary(_directory);

        Assert.Multiple(() =>
        {
            Assert.That(
                library.BuildSavePath("Vehicle"),
                Is.EqualTo(Path.Combine(_directory, "Vehicle.cantemplate")));
            Assert.That(
                library.BuildSavePath("Vehicle.cantemplate"),
                Is.EqualTo(Path.Combine(_directory, "Vehicle.cantemplate")));
            Assert.That(
                () => library.BuildSavePath("Vehicle.v1"),
                Throws.TypeOf<ArgumentException>());
            Assert.That(
                () => library.BuildSavePath(@"..\outside"),
                Throws.TypeOf<ArgumentException>());
            Assert.That(
                () => library.BuildSavePath(@"folder\inside"),
                Throws.TypeOf<ArgumentException>());
        });
    }
}
