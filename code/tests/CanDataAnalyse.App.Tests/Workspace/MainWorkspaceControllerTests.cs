using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;
using System.IO;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class MainWorkspaceControllerTests
{
    [Test]
    public void LoadsSignalsInDbcOrderWithStableColors()
    {
        var controller = new MainWorkspaceController();

        var result = controller.LoadDatabase(
            "sample.dbc",
            SuccessfulResult());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(controller.Messages.Select(message => message.Name), Is.EqualTo(
                new[] { "SecondMessage", "FirstMessage" }));
            Assert.That(
                controller.Messages.SelectMany(message => message.Signals)
                    .Select(signal => signal.Name),
                Is.EqualTo(new[] { "SignalB", "SignalA", "SignalC" }));
            Assert.That(
                controller.Messages.SelectMany(message => message.Signals)
                    .Select(signal => signal.Color)
                    .Distinct()
                    .Count(),
                Is.EqualTo(3));
        });
    }

    [Test]
    public void VisibleMessagesDefaultToIdOrderWithoutChangingDbcOrder()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());

        Assert.Multiple(() =>
        {
            Assert.That(controller.SignalSortMode, Is.EqualTo(SignalTreeSortMode.Id));
            Assert.That(
                controller.VisibleMessages.Select(message => message.Definition.Id),
                Is.EqualTo(new uint[] { 0x100, 0x200 }));
            Assert.That(
                controller.Messages.Select(message => message.Definition.Id),
                Is.EqualTo(new uint[] { 0x200, 0x100 }));
        });
    }

    [Test]
    public void AlphabeticalSortOnlyChangesVisibleMessageOrder()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;

        controller.SetSignalSortMode(SignalTreeSortMode.Alphabetical);

        Assert.Multiple(() =>
        {
            Assert.That(
                controller.VisibleMessages.Select(message => message.Name),
                Is.EqualTo(new[] { "FirstMessage", "SecondMessage" }));
            Assert.That(
                controller.Messages.Select(message => message.Name),
                Is.EqualTo(new[] { "SecondMessage", "FirstMessage" }));
            Assert.That(controller.SelectedSignals.Single().SignalName, Is.EqualTo("SignalB"));
        });
    }

    [Test]
    public void FailedDatabaseLoadPreservesCurrentDatabaseAndSelection()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;

        var result = controller.LoadDatabase(
            "bad.dbc",
            new DbcParseResult(
                new CanDatabase(Array.Empty<CanMessageDefinition>()),
                new[]
                {
                    new DbcParseDiagnostic(
                        DbcDiagnosticSeverity.Error,
                        "BAD",
                        "bad dbc",
                        null)
                }));

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(controller.DatabasePath, Is.EqualTo("sample.dbc"));
            Assert.That(controller.SelectedSignals, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void RepositoryClassicDbcLoadsWhenInvalidSignalIsSkipped()
    {
        var dbcPath = Path.Combine(FindRepositoryRoot(), "assets", "temp.dbc");
        var parsed = new DbcParserLibAdapter().ParseFile(dbcPath);
        var controller = new MainWorkspaceController();

        var result = controller.LoadDatabase(dbcPath, parsed);

        var message = controller.Messages.Single(item => item.Definition.Id == 0x241);
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(message.Signals.Select(signal => signal.Name), Does.Contain("Volt"));
            Assert.That(message.Signals.Select(signal => signal.Name), Does.Not.Contain("current"));
            Assert.That(parsed.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(diagnostic =>
                diagnostic.Severity == DbcDiagnosticSeverity.Warning &&
                diagnostic.Code == "DBC_SIGNAL_OUT_OF_RANGE"));
        });
    }

    [TestCase("signalb")]
    [TestCase("secondmessage")]
    [TestCase("0x200")]
    [TestCase("512")]
    [TestCase("km/h")]
    public void SearchMatchesSupportedSignalFieldsWithoutChangingSelection(string search)
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;

        controller.ApplySearch(search);

        Assert.Multiple(() =>
        {
            Assert.That(controller.VisibleMessages, Has.Count.EqualTo(1));
            Assert.That(controller.VisibleMessages[0].Name, Is.EqualTo("SecondMessage"));
            Assert.That(controller.SelectedSignals, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void SignalSearchExpandsMessageAndKeepsSiblingSignalsVisible()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());

        controller.ApplySearch("SignalB");

        var message = controller.VisibleMessages.Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.IsExpanded, Is.True);
            Assert.That(message.Signals, Has.Count.EqualTo(2));
            Assert.That(message.Signals.All(signal => signal.IsVisible), Is.True);
            Assert.That(message.Signals[0].IsSearchMatch, Is.True);
            Assert.That(message.Signals[1].IsSearchMatch, Is.False);
        });
    }

    [Test]
    public void ClearingSearchExpandsSelectedMessagesWithoutCollapsingUserExpandedMessages()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[1].Signals[0].IsSelected = true;
        controller.ApplySearch("SignalB");

        controller.ApplySearch(string.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(controller.VisibleMessages, Has.Count.EqualTo(2));
            Assert.That(controller.Messages[0].IsExpanded, Is.True);
            Assert.That(controller.Messages[1].IsExpanded, Is.True);
            Assert.That(
                controller.Messages.SelectMany(message => message.Signals)
                    .Any(signal => signal.IsSearchMatch),
                Is.False);
        });
    }

    [Test]
    public void SelectingAnotherSignalDoesNotCollapseUserExpandedUnselectedMessages()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].IsExpanded = true;

        controller.Messages[1].Signals[0].IsSelected = true;
        controller.NotifySignalSelectionChanged();

        Assert.Multiple(() =>
        {
            Assert.That(controller.Messages[0].Signals.Any(signal => signal.IsSelected), Is.False);
            Assert.That(controller.Messages[0].IsExpanded, Is.True);
            Assert.That(controller.Messages[1].IsExpanded, Is.True);
        });
    }

    [Test]
    public void OnlySelectedModeShowsOnlySelectedSignalsAndParentMessages()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[1].IsSelected = true;
        controller.Messages[1].Signals[0].IsSelected = true;

        controller.SetShowOnlySelectedSignals(true);

        Assert.Multiple(() =>
        {
            Assert.That(controller.ShowOnlySelectedSignals, Is.True);
            Assert.That(controller.VisibleMessages.Select(message => message.Name), Is.EqualTo(
                new[] { "FirstMessage", "SecondMessage" }));
            Assert.That(
                controller.Messages[0].Signals.Where(signal => signal.IsVisible)
                    .Select(signal => signal.Name),
                Is.EqualTo(new[] { "SignalA" }));
            Assert.That(
                controller.Messages[1].Signals.Where(signal => signal.IsVisible)
                    .Select(signal => signal.Name),
                Is.EqualTo(new[] { "SignalC" }));
            Assert.That(controller.Messages.All(message => message.IsExpanded), Is.True);
        });
    }

    [Test]
    public void OnlySelectedSearchFiltersWithinSelectedSignals()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;
        controller.Messages[0].Signals[1].IsSelected = true;
        controller.Messages[1].Signals[0].IsSelected = true;
        controller.SetShowOnlySelectedSignals(true);

        controller.ApplySearch("SignalA");

        Assert.Multiple(() =>
        {
            Assert.That(controller.VisibleMessages.Single().Name, Is.EqualTo("SecondMessage"));
            Assert.That(
                controller.VisibleMessages.Single().Signals.Where(signal => signal.IsVisible)
                    .Select(signal => signal.Name),
                Is.EqualTo(new[] { "SignalB", "SignalA" }));
            Assert.That(controller.Messages[0].Signals[1].IsSearchMatch, Is.True);
            Assert.That(controller.Messages[0].Signals[0].IsSearchMatch, Is.False);
        });
    }

    [Test]
    public void ClearingSearchInOnlySelectedModeKeepsSelectionAndRestoresSelectedList()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;
        controller.Messages[1].Signals[0].IsSelected = true;
        controller.SetShowOnlySelectedSignals(true);
        controller.ApplySearch("SignalB");

        controller.ApplySearch(string.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(controller.SelectedSignals.Select(signal => signal.SignalName), Is.EqualTo(
                new[] { "SignalB", "SignalC" }));
            Assert.That(controller.VisibleMessages.Select(message => message.Name), Is.EqualTo(
                new[] { "FirstMessage", "SecondMessage" }));
            Assert.That(controller.Messages.All(message => message.IsExpanded), Is.True);
            Assert.That(
                controller.Messages.SelectMany(message => message.Signals)
                    .Where(signal => signal.IsVisible)
                    .Select(signal => signal.Name),
                Is.EqualTo(new[] { "SignalB", "SignalC" }));
        });
    }

    [Test]
    public void SignalPanelCollapsedStateDefaultsExpandedAndCanToggle()
    {
        var controller = new MainWorkspaceController();

        controller.SetSignalPanelCollapsed(true);

        Assert.Multiple(() =>
        {
            Assert.That(controller.IsSignalPanelCollapsed, Is.True);
        });
    }

    [Test]
    public void ApplyingLatestCoverageMarksMissingMessagesAndSignalsButKeepsSelectionAllowed()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;

        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>(),
            CompletedSummary(),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                new[] { controller.Messages[0].Signals[0].ToSelectedSignal() },
                new[] { new ObservedMessageKey(0x200, CanFrameFormat.Standard) })));

        controller.Messages[1].Signals[0].IsSelected = true;

        Assert.Multiple(() =>
        {
            Assert.That(controller.Messages[0].IsMissingInLatestLog, Is.False);
            Assert.That(controller.Messages[0].Signals[0].IsMissingInLatestLog, Is.True);
            Assert.That(controller.Messages[0].Signals[0].CoverageText, Is.EqualTo("日志中未出现"));
            Assert.That(controller.Messages[1].IsMissingInLatestLog, Is.True);
            Assert.That(controller.Messages[1].CoverageText, Is.EqualTo("日志中未出现"));
            Assert.That(controller.Messages[1].Signals[0].IsSelected, Is.True);
        });
    }

    [Test]
    public void ReplacingLogClearsLatestCoverageState()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>(),
            CompletedSummary(),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                Array.Empty<ObservedMessageKey>())));

        controller.SetLog("sample.asc", null, null);

        Assert.That(
            controller.Messages.SelectMany(message => message.Signals)
                .Any(signal => signal.IsMissingInLatestLog),
            Is.False);
    }

    [Test]
    public void CanceledCoverageResultDoesNotWriteMissingState()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());

        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>(),
            new LogParseSummary(
                LogParseStatus.Canceled,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                false),
            new SignalDecodingSummary(
                0,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                Array.Empty<ObservedMessageKey>())));

        Assert.That(controller.Messages.Any(message => message.IsMissingInLatestLog), Is.False);
    }

    [Test]
    public void HideMissingMessagesHidesUnobservedMessagesAndRestoresWhenDisabledOrLogReplaced()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>(),
            CompletedSummary(),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                new[] { new ObservedMessageKey(0x200, CanFrameFormat.Standard) })));

        controller.SetHideMissingMessages(true);

        Assert.Multiple(() =>
        {
            Assert.That(controller.HideMissingMessages, Is.True);
            Assert.That(
                controller.VisibleMessages.Select(message => message.Name),
                Is.EqualTo(new[] { "SecondMessage" }));
            Assert.That(controller.Messages[1].IsVisible, Is.False);
        });

        controller.SetLog("other.asc", null, null);

        Assert.That(
            controller.VisibleMessages.Select(message => message.Name),
            Is.EqualTo(new[] { "FirstMessage", "SecondMessage" }));

        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>(),
            CompletedSummary(),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                new[] { new ObservedMessageKey(0x200, CanFrameFormat.Standard) })));

        Assert.That(
            controller.VisibleMessages.Select(message => message.Name),
            Is.EqualTo(new[] { "SecondMessage" }));

        controller.SetHideMissingMessages(false);

        Assert.That(
            controller.VisibleMessages.Select(message => message.Name),
            Is.EqualTo(new[] { "FirstMessage", "SecondMessage" }));
    }

    [Test]
    public void HideMissingMessagesCombinesWithSearchAndOnlySelected()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.Messages[0].Signals[0].IsSelected = true;
        controller.Messages[1].Signals[0].IsSelected = true;
        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>(),
            CompletedSummary(),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                new[] { new ObservedMessageKey(0x200, CanFrameFormat.Standard) })));

        controller.SetShowOnlySelectedSignals(true);
        controller.SetHideMissingMessages(true);
        controller.ApplySearch("Signal");

        Assert.That(
            controller.VisibleMessages.Select(message => message.Name),
            Is.EqualTo(new[] { "SecondMessage" }));
    }

    [Test]
    public void SelectedSignalsAlwaysFollowDbcTreeOrder()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        var signals = controller.Messages.SelectMany(message => message.Signals).ToArray();

        signals[2].IsSelected = true;
        signals[0].IsSelected = true;

        Assert.That(
            controller.SelectedSignals.Select(signal => signal.SignalName),
            Is.EqualTo(new[] { "SignalB", "SignalC" }));
    }

    [Test]
    public void ChangingSelectionKeepsExistingGeneratedSources()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.SetGeneratedSources(Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>());

        controller.Messages[0].Signals[0].IsSelected = true;

        Assert.That(controller.HasGeneratedResult, Is.True);
    }

    [Test]
    public void ReplacingLogClearsGeneratedSources()
    {
        var controller = new MainWorkspaceController();
        controller.SetGeneratedSources(Array.Empty<CanDataAnalyse.Core.Charting.ChartSeriesSource>());

        controller.SetLog("sample.asc", null, null);

        Assert.That(controller.HasGeneratedResult, Is.False);
    }

    [Test]
    public void CsvLogRequiresPassedTemplateMatchBeforeGeneration()
    {
        var controller = new MainWorkspaceController(new StubChartLoader());
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        controller.Messages[0].Signals[0].IsSelected = true;

        var exception = Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.GenerateAsync());

        Assert.That(exception!.Message, Does.Contain("CSV 模板匹配验证未通过"));
    }

    [Test]
    public void PassedTemplateMatchAllowsCsvGeneration()
    {
        var controller = new MainWorkspaceController(new StubChartLoader());
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        controller.UpdateCsvTemplateMatch(CsvTemplateMatchResult.Passed(
            100,
            100,
            Array.Empty<CsvTemplateMatchIssue>()));
        controller.Messages[0].Signals[0].IsSelected = true;

        Assert.That(async () => await controller.GenerateAsync(), Throws.Nothing);
    }

    [Test]
    public void CsvLogRequiresPassedTemplateMatchBeforeFollowing()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        controller.Messages[0].Signals[0].IsSelected = true;

        var exception = Assert.Throws<InvalidOperationException>(
            () => controller.ValidateFollowPrerequisites());

        Assert.That(exception!.Message, Does.Contain("CSV 模板匹配验证未通过"));
    }

    [Test]
    public void PassedTemplateMatchAllowsCsvFollowing()
    {
        var controller = new MainWorkspaceController();
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        controller.UpdateCsvTemplateMatch(CsvTemplateMatchResult.Passed(
            100,
            100,
            Array.Empty<CsvTemplateMatchIssue>()));
        controller.Messages[0].Signals[0].IsSelected = true;

        Assert.That(() => controller.ValidateFollowPrerequisites(), Throws.Nothing);
    }

    [Test]
    public void AscLogDoesNotRequireCsvTemplateMatch()
    {
        var controller = new MainWorkspaceController(new StubChartLoader());
        controller.LoadDatabase("sample.dbc", SuccessfulResult());
        controller.SetLog("sample.asc", null, null);
        controller.Messages[0].Signals[0].IsSelected = true;

        Assert.That(async () => await controller.GenerateAsync(), Throws.Nothing);
    }

    [Test]
    public void ChangingCsvLogResetsTemplateMatch()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        controller.UpdateCsvTemplateMatch(CsvTemplateMatchResult.Passed(
            100,
            100,
            Array.Empty<CsvTemplateMatchIssue>()));

        controller.SetLog("other.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");

        Assert.That(controller.CsvTemplateMatch.Status, Is.EqualTo(CsvTemplateMatchStatus.NotValidated));
    }

    private static DbcParseResult SuccessfulResult()
    {
        return new DbcParseResult(
            new CanDatabase(new[]
            {
                Message(
                    0x200,
                    "SecondMessage",
                    Signal("SignalB", "km/h"),
                    Signal("SignalA", "V")),
                Message(
                    0x100,
                    "FirstMessage",
                    Signal("SignalC", "A"))
            }),
            new[]
            {
                new DbcParseDiagnostic(
                    DbcDiagnosticSeverity.Warning,
                    "WARNING",
                    "warning",
                    1)
            });
    }

    private static CanMessageDefinition Message(
        uint id,
        string name,
        params CanSignalDefinition[] signals) =>
        new(id, CanFrameFormat.Standard, name, 8, "ECU", signals);

    private static CanSignalDefinition Signal(string name, string unit) =>
        new(
            name,
            0,
            8,
            SignalByteOrder.Intel,
            false,
            1,
            0,
            0,
            255,
            unit,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

    private static LogParseSummary CompletedSummary() =>
        new(
            LogParseStatus.Completed,
            1,
            1,
            0,
            0,
            0,
            0,
            0,
            0,
            false);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "code", "CANDataAnalyse.sln")) &&
                Directory.Exists(Path.Combine(directory.FullName, "assets")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }

    private sealed class StubChartLoader : IWorkspaceChartLoader
    {
        public Task<ChartLogSeriesLoadResult> LoadAsync(
            CanDatabase database,
            LogParseRequest request,
            IEnumerable<SelectedSignal> selectedSignals,
            IProgress<LogParseProgress>? progress,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ChartLogSeriesLoadResult(
                Array.Empty<ChartSeriesSource>(),
                new LogParseSummary(
                    LogParseStatus.Completed,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    false),
                new SignalDecodingSummary(
                    0,
                    0,
                    Array.Empty<uint>(),
                    0,
                    Array.Empty<SelectedSignal>())));
    }
}
