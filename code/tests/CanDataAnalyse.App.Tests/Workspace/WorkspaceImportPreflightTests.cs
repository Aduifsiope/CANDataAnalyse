using System.IO;
using CanDataAnalyse.App.Workspace;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class WorkspaceImportPreflightTests
{
    [Test]
    public void AcceptsOneDbcAndOneLog()
    {
        var dbc = WriteFile("sample.dbc");
        var asc = WriteFile("sample.asc");

        var result = WorkspaceImportPreflight.Analyze(new[] { dbc, asc });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.True);
            Assert.That(result.DatabasePath, Is.EqualTo(dbc));
            Assert.That(result.LogPath, Is.EqualTo(asc));
            Assert.That(result.Errors, Is.Empty);
        });
    }

    [Test]
    public void AcceptsCaseInsensitiveExtensions()
    {
        var dbc = WriteFile("sample.DBC");
        var csv = WriteFile("sample.CSV");

        var result = WorkspaceImportPreflight.Analyze(new[] { dbc, csv });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.True);
            Assert.That(result.DatabasePath, Is.EqualTo(dbc));
            Assert.That(result.LogPath, Is.EqualTo(csv));
        });
    }

    [Test]
    public void RejectsUnsupportedFilesWithoutPartialPlan()
    {
        var txt = WriteFile("sample.txt");

        var result = WorkspaceImportPreflight.Analyze(new[] { txt });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.False);
            Assert.That(result.DatabasePath, Is.Null);
            Assert.That(result.LogPath, Is.Null);
            Assert.That(result.Errors.Single(), Does.Contain("不支持"));
        });
    }

    [Test]
    public void RejectsMultipleDatabasesWithoutPartialPlan()
    {
        var first = WriteFile("first.dbc");
        var second = WriteFile("second.dbc");
        var log = WriteFile("sample.asc");

        var result = WorkspaceImportPreflight.Analyze(new[] { first, second, log });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.False);
            Assert.That(result.DatabasePath, Is.Null);
            Assert.That(result.LogPath, Is.Null);
            Assert.That(result.Errors.Single(), Does.Contain("只能导入一个 DBC"));
        });
    }

    [Test]
    public void RejectsMultipleLogsWithoutPartialPlan()
    {
        var dbc = WriteFile("sample.dbc");
        var asc = WriteFile("sample.asc");
        var csv = WriteFile("sample.csv");

        var result = WorkspaceImportPreflight.Analyze(new[] { dbc, asc, csv });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.False);
            Assert.That(result.DatabasePath, Is.Null);
            Assert.That(result.LogPath, Is.Null);
            Assert.That(result.Errors.Single(), Does.Contain("只能导入一个日志"));
        });
    }

    [Test]
    public void RejectsDirectories()
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var result = WorkspaceImportPreflight.Analyze(new[] { directory });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.False);
            Assert.That(result.Errors.Single(), Does.Contain("文件夹"));
        });
    }

    [Test]
    public void RejectsMissingFiles()
    {
        var missing = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.dbc");

        var result = WorkspaceImportPreflight.Analyze(new[] { missing });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.False);
            Assert.That(result.Errors.Single(), Does.Contain("不存在"));
        });
    }

    [Test]
    public void RejectsEmptyInput()
    {
        var result = WorkspaceImportPreflight.Analyze(Array.Empty<string>());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsAccepted, Is.False);
            Assert.That(result.Errors.Single(), Does.Contain("请选择"));
        });
    }

    private static string WriteFile(string fileName)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}-{fileName}");
        File.WriteAllText(path, string.Empty);
        return path;
    }
}
