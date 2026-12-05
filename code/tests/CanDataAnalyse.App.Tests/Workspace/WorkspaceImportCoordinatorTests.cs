using System.IO;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class WorkspaceImportCoordinatorTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ImportCannotCommitAfterCancellationOrWorkspaceReplacement(bool cancel)
    {
        var controller = new MainWorkspaceController();
        using var cancellation = new CancellationTokenSource();
        var parser = new FakeDbcParser(SuccessfulResult()) { BeforeReturn = () =>
        {
            if (cancel) cancellation.Cancel();
            else controller.LoadDatabase("new-selection.dbc", SuccessfulResult());
        } };
        var result = await CreateCoordinator(controller, parser).ImportAsync([WriteFile("late.dbc")], cancellation.Token);
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(controller.DatabasePath, Is.EqualTo(cancel ? null : "new-selection.dbc"));
    }

    [Test]
    public async Task ImportsNewDatabaseAndAscLog()
    {
        var dbc = WriteFile("sample.dbc");
        var asc = WriteFile("sample.asc");
        var controller = new MainWorkspaceController();
        var coordinator = CreateCoordinator(controller, new FakeDbcParser(SuccessfulResult()));

        var result = await coordinator.ImportAsync(new[] { dbc, asc });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(controller.DatabasePath, Is.EqualTo(Path.GetFullPath(dbc)));
            Assert.That(controller.LogPath, Is.EqualTo(Path.GetFullPath(asc)));
            Assert.That(controller.CsvTemplate, Is.Null);
        });
    }

    [Test]
    public async Task CsvImportWithoutExistingTemplateLeavesResolutionToDiscovery()
    {
        var csv = WriteFile("sample.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate();
        var selector = new FakeTemplateSelector(template, "selected.cantemplate");
        var controller = new MainWorkspaceController();
        var coordinator = CreateCoordinator(
            controller,
            new FakeDbcParser(SuccessfulResult()),
            selector);

        var result = await coordinator.ImportAsync(new[] { csv });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(selector.CallCount, Is.Zero);
            Assert.That(controller.LogPath, Is.EqualTo(Path.GetFullPath(csv)));
            Assert.That(controller.CsvTemplate, Is.Null);
            Assert.That(controller.CsvTemplatePath, Is.Null);
        });
    }

    [Test]
    public async Task NewCsvInvalidatesExistingTemplate()
    {
        var first = WriteFile("first.csv");
        var second = WriteFile("second.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate();
        var selector = new FakeTemplateSelector(template, "selected.cantemplate");
        var controller = new MainWorkspaceController();
        controller.SetLog(first, template, "existing.cantemplate");
        var coordinator = CreateCoordinator(
            controller,
            new FakeDbcParser(SuccessfulResult()),
            selector,
            new FakeReplacementPrompt(true));

        var result = await coordinator.ImportAsync(new[] { second });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(selector.CallCount, Is.Zero);
            Assert.That(controller.LogPath, Is.EqualTo(Path.GetFullPath(second)));
            Assert.That(controller.CsvTemplate, Is.Null);
            Assert.That(controller.CsvTemplatePath, Is.Null);
        });
    }

    [Test]
    public async Task CancelingReplacementPreservesExistingState()
    {
        var oldLog = WriteFile("old.asc");
        var newLog = WriteFile("new.asc");
        var controller = new MainWorkspaceController();
        controller.SetLog(oldLog, null, null);
        var prompt = new FakeReplacementPrompt(false);
        var coordinator = CreateCoordinator(
            controller,
            new FakeDbcParser(SuccessfulResult()),
            replacementPrompt: prompt);

        var result = await coordinator.ImportAsync(new[] { newLog });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsCanceled, Is.True);
            Assert.That(prompt.Items.Single(), Does.Contain("日志"));
            Assert.That(controller.LogPath, Is.EqualTo(oldLog));
        });
    }

    [Test]
    public async Task DatabaseParseFailurePreservesPreviousDatabase()
    {
        var oldDbc = WriteFile("old.dbc");
        var badDbc = WriteFile("bad.dbc");
        var controller = new MainWorkspaceController();
        controller.LoadDatabase(oldDbc, SuccessfulResult());
        var coordinator = CreateCoordinator(
            controller,
            new FakeDbcParser(FailedResult()),
            replacementPrompt: new FakeReplacementPrompt(true));

        var result = await coordinator.ImportAsync(new[] { badDbc });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(controller.DatabasePath, Is.EqualTo(oldDbc));
        });
    }

    private static WorkspaceImportCoordinator CreateCoordinator(
        MainWorkspaceController controller,
        IDbcParser dbcParser,
        IWorkspaceTemplateSelector? templateSelector = null,
        IWorkspaceReplacementPrompt? replacementPrompt = null) =>
        new(
            controller,
            dbcParser,
            templateSelector ?? new FakeTemplateSelector(null, null),
            replacementPrompt ?? new FakeReplacementPrompt(true));

    private static string WriteFile(string fileName)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}-{fileName}");
        File.WriteAllText(path, string.Empty);
        return path;
    }

    private static DbcParseResult SuccessfulResult() =>
        new(
            new CanDatabase(new[]
            {
                new CanMessageDefinition(
                    0x100,
                    CanFrameFormat.Standard,
                    "Message",
                    8,
                    "ECU",
                    new[]
                    {
                        new CanSignalDefinition(
                            "Signal",
                            0,
                            8,
                            SignalByteOrder.Intel,
                            false,
                            1,
                            0,
                            0,
                            255,
                            string.Empty,
                            Array.Empty<string>(),
                            Array.Empty<CanValueDescription>())
                    })
            }),
            Array.Empty<DbcParseDiagnostic>());

    private static DbcParseResult FailedResult() =>
        new(
            new CanDatabase(Array.Empty<CanMessageDefinition>()),
            new[]
            {
                new DbcParseDiagnostic(
                    DbcDiagnosticSeverity.Error,
                    "BAD",
                    "DBC 解析失败",
                    1)
            });

    private sealed class FakeDbcParser : IDbcParser
    {
        internal Action? BeforeReturn { get; init; }
        private readonly DbcParseResult _result;

        public FakeDbcParser(DbcParseResult result)
        {
            _result = result;
        }

        public DbcParseResult ParseFile(string filePath) { BeforeReturn?.Invoke(); return _result; }
    }

    private sealed class FakeTemplateSelector : IWorkspaceTemplateSelector
    {
        private readonly CsvTemplate? _template;
        private readonly string? _templatePath;

        public FakeTemplateSelector(CsvTemplate? template, string? templatePath)
        {
            _template = template;
            _templatePath = templatePath;
        }

        public int CallCount { get; private set; }

        public bool TrySelectTemplate(out CsvTemplate? template, out string? templatePath)
        {
            CallCount++;
            template = _template;
            templatePath = _templatePath;
            return template is not null && templatePath is not null;
        }
    }

    private sealed class FakeReplacementPrompt : IWorkspaceReplacementPrompt
    {
        private readonly bool _confirm;

        public FakeReplacementPrompt(bool confirm)
        {
            _confirm = confirm;
        }

        public IReadOnlyList<string> Items { get; private set; } = Array.Empty<string>();

        public bool ConfirmReplacement(IReadOnlyList<string> replacementItems)
        {
            Items = replacementItems.ToArray();
            return _confirm;
        }
    }
}
