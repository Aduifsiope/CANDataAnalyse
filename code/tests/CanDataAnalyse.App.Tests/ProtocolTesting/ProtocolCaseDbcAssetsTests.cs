using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolCaseDbcAssetsTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task FailedSaveDoesNotRebindTheLiveDocument(bool newVersion)
    {
        var (model, _) = await CreateAsync(); await using var owned = model;
        var original = Path.Combine(root, "original.cantest.json");
        await model.SaveCaseAsync(original);
        var before = model.Document.Definition;
        var dbc = model.DbcPath;
        var blocked = Path.Combine(root, "blocked.cantest.json");
        Directory.CreateDirectory(blocked);
        Assert.CatchAsync(async () => await model.SaveCaseAsync(blocked, newVersion ? "2.0" : null));
        Assert.That(model.Document.Definition, Is.SameAs(before));
        Assert.That(model.Document.FilePath, Is.EqualTo(original));
        Assert.That(model.DbcPath, Is.EqualTo(dbc));
        Assert.That(model.Document.IsDirty, Is.False);
    }

    [Test]
    public async Task RevisionCopyCarriesItsDbcWithoutEditingCurrentDocument()
    {
        var (model, source) = await CreateAsync(); await using var owned = model;
        var original = Path.Combine(root, "original.cantest.json");
        await model.SaveCaseAsync(original);
        var before = model.Document.Definition;
        var revision = new TestCaseRevision(Guid.NewGuid(), "unused", original, 0, DateTimeOffset.UtcNow, null, "unused", before);
        var copy = Path.Combine(root, "elsewhere", "copy.cantest.json");
        await model.CopyRevisionAsync(copy, revision);
        File.Delete(source);
        File.Delete(model.DbcPath!);
        await using var reopened = new ProtocolTestWorkspaceModel();
        await reopened.Document.LoadAsync(copy); await reopened.LoadBoundDbcAsync();
        Assert.That(reopened.Database, Is.Not.Null);
        Assert.That(reopened.DbcHash, Is.EqualTo(before.Dbc!.Sha256));
        Assert.That(model.Document.Definition, Is.SameAs(before));
        Assert.That(model.Document.FilePath, Is.EqualTo(original));
    }

    private string root = null!;
    [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(), "case-dbc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void TearDown() => Directory.Delete(root, true);

    private async Task<(ProtocolTestWorkspaceModel Model, string Source)> CreateAsync()
    {
        var source = Path.Combine(root, "original.dbc");
        await File.WriteAllTextAsync(source, "BO_ 256 Status: 1 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"V\" ECU\n");
        var model = new ProtocolTestWorkspaceModel();
        model.Document.New(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Portable", InjectionSuite = new() });
        await model.LoadDbcAsync(source); return (model, source);
    }

    [Test]
    public async Task SaveCreatesABoundCopyAndUsesItForTheCurrentRun()
    {
        var (model, source) = await CreateAsync(); await using var owned = model;
        var path = Path.Combine(root, "cases", "case.cantest.json"); await model.SaveCaseAsync(path);
        var binding = model.Document.Definition.Dbc!;
        Assert.That(binding.RelativePath, Does.StartWith("case.assets"));
        Assert.That(Path.IsPathRooted(binding.RelativePath!), Is.False);
        Assert.That(model.DbcPath, Is.Not.EqualTo(source));
        Assert.That(await File.ReadAllBytesAsync(model.DbcPath!), Is.EqualTo(await File.ReadAllBytesAsync(source)));
        Assert.That(model.Document.IsDirty, Is.False);
    }

    [Test]
    public async Task MovingCaseAndAssetsWorksAfterTheOriginalSourceIsDeleted()
    {
        var (model, source) = await CreateAsync(); await using var owned = model;
        var directory = Path.Combine(root, "before"); var path = Path.Combine(directory, "case.cantest.json");
        await model.SaveCaseAsync(path); var hash = model.Document.Definition.Dbc!.Sha256;
        File.Delete(source);
        var moved = Path.Combine(root, "moved"); Directory.Move(directory, moved);
        await using var reopened = new ProtocolTestWorkspaceModel();
        await reopened.Document.LoadAsync(Path.Combine(moved, "case.cantest.json")); await reopened.LoadBoundDbcAsync();
        Assert.That(reopened.Database, Is.Not.Null); Assert.That(reopened.DbcHash, Is.EqualTo(hash));
        Assert.That(reopened.Document.IsDirty, Is.False); Assert.That(reopened.BoundDbcError, Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MissingOrChangedAssetsCannotReuseThePreviousCasesDatabase(bool corrupt)
    {
        var (model, _) = await CreateAsync(); await using var owned = model;
        var path = Path.Combine(root, "case.cantest.json"); await model.SaveCaseAsync(path);
        var copy = model.DbcPath!;
        if (corrupt) await File.WriteAllTextAsync(copy, "BO_ 257 Wrong: 0 ECU\n"); else File.Delete(copy);
        await model.Document.LoadAsync(path); await model.LoadBoundDbcAsync();
        Assert.That(model.Database, Is.Null); Assert.That(model.DbcPath, Is.Null); Assert.That(model.Signals, Is.Empty);
        Assert.That(model.BoundDbcError, Is.EqualTo(corrupt ? "Case.Dbc.ContentChanged" : "Case.Dbc.LocateRequired"));
        Assert.That(model.Validate().Select(issue => issue.Code), Does.Contain("DBC_REQUIRED"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task LegacyFilenameBindingAutoLoadsWithoutRewritingTheCase(bool uppercaseHash)
    {
        var (model, source) = await CreateAsync(); await using var owned = model;
        var path = Path.Combine(root, "old.cantest.json");
        if (uppercaseHash) model.Document.Edit(model.Document.Definition with { Dbc = model.Document.Definition.Dbc! with
            { Sha256 = model.Document.Definition.Dbc!.Sha256.ToUpperInvariant() } });
        await new TestCaseFileStore().SaveAsync(path, model.Document.Definition);
        var before = await File.ReadAllBytesAsync(path);
        await model.Document.LoadAsync(path); await model.LoadBoundDbcAsync();
        Assert.That(model.DbcPath, Is.EqualTo(source)); Assert.That(model.Document.IsDirty, Is.False);
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(before));
    }

    [Test]
    public async Task SaveAsAndNewVersionKeepIndependentRelativeAssets()
    {
        var (model, _) = await CreateAsync(); await using var owned = model;
        var first = Path.Combine(root, "one", "first.cantest.json"); await model.SaveCaseAsync(first);
        var firstBytes = await File.ReadAllBytesAsync(first); var firstCopy = model.DbcPath!;
        var second = Path.Combine(root, "two", "second.cantest.json"); await model.SaveCaseAsync(second, "2.0");
        Assert.That(model.Document.Definition.UserVersion, Is.EqualTo("2.0"));
        Assert.That(model.DbcPath, Is.Not.EqualTo(firstCopy)); Assert.That(File.Exists(firstCopy), Is.True);
        Assert.That(await File.ReadAllBytesAsync(first), Is.EqualTo(firstBytes));
        await using var reopened = new ProtocolTestWorkspaceModel(); await reopened.Document.LoadAsync(second); await reopened.LoadBoundDbcAsync();
        Assert.That(reopened.Database, Is.Not.Null);
    }

    [Test]
    public async Task ChangedLoadedContentCannotBeSilentlyBundled()
    {
        var (model, source) = await CreateAsync(); await using var owned = model;
        var path = Path.Combine(root, "case.cantest.json");
        await File.WriteAllTextAsync(source, "BO_ 257 Changed: 0 ECU\n");
        Assert.ThrowsAsync<InvalidDataException>(async () => await model.SaveCaseAsync(path));
        Assert.That(File.Exists(path), Is.False);
    }
}
