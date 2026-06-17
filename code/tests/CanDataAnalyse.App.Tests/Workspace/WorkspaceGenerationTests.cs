using System.IO;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class WorkspaceGenerationTests
{
    [Test]
    public void GenerateRejectsMissingPrerequisites()
    {
        var controller = new MainWorkspaceController();

        var exception = Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.GenerateAsync());

        Assert.That(exception!.Message, Does.Contain("DBC"));
    }

    [Test]
    public async Task GeneratesRepositoryAscSampleInDbcOrder()
    {
        var root = FindRepositoryRoot();
        var sampleDirectory = Path.Combine(root, "assets", "chart-samples");
        var controller = new MainWorkspaceController();
        var dbcPath = Path.Combine(sampleDirectory, "chart-sample.dbc");
        var parseResult = new DbcParserLibAdapter().ParseFile(dbcPath);
        controller.LoadDatabase(dbcPath, parseResult);
        foreach (var signal in controller.Messages.SelectMany(message => message.Signals))
        {
            signal.IsSelected = true;
        }

        controller.SetLog(
            Path.Combine(sampleDirectory, "chart-sample.asc"),
            null,
            null);

        var result = await controller.GenerateAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Sources.Select(source =>
                source.Series.Signal.SignalName), Is.EqualTo(
                new[] { "VehicleSpeed", "CoolantTemperature", "DriveState" }));
            Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(5));
            Assert.That(result.DecodingSummary.UnknownFrameCount, Is.Zero);
            Assert.That(controller.HasGeneratedResult, Is.True);
        });
    }

    [Test]
    public async Task GeneratesRepositoryCsvSampleWithTemplate()
    {
        var root = FindRepositoryRoot();
        var sampleDirectory = Path.Combine(root, "assets", "chart-samples");
        var controller = new MainWorkspaceController();
        var dbcPath = Path.Combine(sampleDirectory, "chart-sample.dbc");
        controller.LoadDatabase(
            dbcPath,
            new DbcParserLibAdapter().ParseFile(dbcPath));
        foreach (var signal in controller.Messages.SelectMany(message => message.Signals))
        {
            signal.IsSelected = true;
        }

        var templatePath = Path.Combine(
            sampleDirectory,
            "chart-sample.cantemplate");
        controller.SetLog(
            Path.Combine(sampleDirectory, "chart-sample.csv"),
            new CsvTemplateSerializer().Load(templatePath),
            templatePath);
        controller.UpdateCsvTemplateMatch(CsvTemplateMatchResult.Passed(
            100,
            100,
            Array.Empty<CsvTemplateMatchIssue>()));

        var result = await controller.GenerateAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Sources, Has.Count.EqualTo(3));
            Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(5));
            Assert.That(result.DecodingSummary.DecodeFailureCount, Is.Zero);
        });
    }

    [Test]
    public async Task GeneratesTemp2CsvWithVectorExtendedDbcIds()
    {
        var assets = Path.Combine(FindRepositoryRoot(), "assets");
        var controller = new MainWorkspaceController();
        var dbcPath = Path.Combine(assets, "temp2.dbc");
        controller.LoadDatabase(
            dbcPath,
            new DbcParserLibAdapter().ParseFile(dbcPath));
        controller.Messages
            .Single(message => message.Name == "b2a_sum_info1")
            .Signals
            .Single(signal => signal.Name == "soc")
            .IsSelected = true;
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "temp2",
            Columns = new CsvColumnMappings(
                Timestamp: 3,
                CanId: 4,
                Dlc: 7,
                Data: null,
                DataColumns: new[] { 8, 9, 10, 11, 12, 13, 14, 15 },
                Direction: 2,
                FrameFormat: 6,
                FrameKind: 5),
            DataFormat = CsvDataFormat.MultipleColumnsHexBytes
        };
        controller.SetLog(
            Path.Combine(assets, "temp2.csv"),
            template,
            Path.Combine(assets, "temp2.cantemplate"));
        controller.UpdateCsvTemplateMatch(CsvTemplateMatchResult.Passed(
            100,
            100,
            Array.Empty<CsvTemplateMatchIssue>()));

        var result = await controller.GenerateAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.ParseSummary.ErrorLines, Is.Zero);
            Assert.That(result.DecodingSummary.UnknownFrameCount, Is.Zero);
            Assert.That(result.Sources, Has.Count.EqualTo(1));
            Assert.That(result.Sources[0].Series.Values, Is.Not.Empty);
        });
    }

    [Test]
    public async Task CanceledGenerationClearsPreviousResult()
    {
        var loader = new StubLoader(new ChartLogSeriesLoadResult(
            Array.Empty<ChartSeriesSource>(),
            new LogParseSummary(
                LogParseStatus.Canceled,
                2,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                false),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>())));
        var controller = new MainWorkspaceController(loader);
        var dbcPath = Path.Combine(
            FindRepositoryRoot(),
            "assets",
            "chart-samples",
            "chart-sample.dbc");
        controller.LoadDatabase(
            dbcPath,
            new DbcParserLibAdapter().ParseFile(dbcPath));
        controller.Messages[0].Signals[0].IsSelected = true;
        controller.SetLog("sample.asc", null, null);
        controller.SetGeneratedSources(Array.Empty<ChartSeriesSource>());

        await controller.GenerateAsync();

        Assert.That(controller.HasGeneratedResult, Is.False);
    }

    [Test]
    public async Task GenerationResultDoesNotOverwriteWorkspaceChangedDuringLoad()
    {
        var loader = new ControlledLoader();
        var controller = new MainWorkspaceController(loader);
        var dbcPath = Path.Combine(
            FindRepositoryRoot(),
            "assets",
            "chart-samples",
            "chart-sample.dbc");
        controller.LoadDatabase(
            dbcPath,
            new DbcParserLibAdapter().ParseFile(dbcPath));
        controller.Messages[0].Signals[0].IsSelected = true;
        controller.SetLog("first.asc", null, null);

        var generation = controller.GenerateAsync();
        await loader.Started.Task;

        controller.SetLog("second.asc", null, null);
        loader.Complete(CompletedResultWithSources(controller.SelectedSignals));
        var result = await generation;

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStale, Is.True);
            Assert.That(controller.HasGeneratedResult, Is.False);
            Assert.That(
                controller.Messages.Any(message => message.IsMissingInLatestLog),
                Is.False);
        });
    }

    [Test]
    public async Task GenerationResultDoesNotOverwriteSignalSelectionChangedDuringLoad()
    {
        var loader = new ControlledLoader();
        var controller = new MainWorkspaceController(loader);
        var dbcPath = Path.Combine(
            FindRepositoryRoot(),
            "assets",
            "chart-samples",
            "chart-sample.dbc");
        controller.LoadDatabase(
            dbcPath,
            new DbcParserLibAdapter().ParseFile(dbcPath));
        controller.Messages[0].Signals[0].IsSelected = true;
        var originalSelection = controller.SelectedSignals;
        controller.SetLog("sample.asc", null, null);

        var generation = controller.GenerateAsync();
        await loader.Started.Task;

        controller.Messages[0].Signals[0].IsSelected = false;
        controller.Messages[0].Signals[1].IsSelected = true;
        controller.NotifySignalSelectionChanged();
        loader.Complete(CompletedResultWithSources(originalSelection));
        var result = await generation;

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStale, Is.True);
            Assert.That(controller.HasGeneratedResult, Is.False);
            Assert.That(
                controller.Messages.Any(message => message.IsMissingInLatestLog),
                Is.False);
        });
    }

    [Test]
    public void CanceledCoverageResultPreservesPreviousCompletedCoverageState()
    {
        var controller = new MainWorkspaceController();
        var dbcPath = Path.Combine(
            FindRepositoryRoot(),
            "assets",
            "chart-samples",
            "chart-sample.dbc");
        controller.LoadDatabase(
            dbcPath,
            new DbcParserLibAdapter().ParseFile(dbcPath));
        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<ChartSeriesSource>(),
            new LogParseSummary(
                LogParseStatus.Completed,
                1,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                false),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                Array.Empty<ObservedMessageKey>())));

        controller.ApplyLatestCoverage(new WorkspaceGenerationResult(
            Array.Empty<ChartSeriesSource>(),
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

        Assert.That(controller.Messages.Any(message => message.IsMissingInLatestLog), Is.True);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "assets", "chart-samples")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private sealed class StubLoader : IWorkspaceChartLoader
    {
        private readonly ChartLogSeriesLoadResult _result;

        public StubLoader(ChartLogSeriesLoadResult result)
        {
            _result = result;
        }

        public Task<ChartLogSeriesLoadResult> LoadAsync(
            CanDatabase database,
            LogParseRequest request,
            IEnumerable<SelectedSignal> selectedSignals,
            IProgress<LogParseProgress>? progress,
            CancellationToken cancellationToken) =>
            Task.FromResult(_result);
    }

    private sealed class ControlledLoader : IWorkspaceChartLoader
    {
        private readonly TaskCompletionSource<ChartLogSeriesLoadResult> _completion = new();

        public TaskCompletionSource Started { get; } = new();

        public Task<ChartLogSeriesLoadResult> LoadAsync(
            CanDatabase database,
            LogParseRequest request,
            IEnumerable<SelectedSignal> selectedSignals,
            IProgress<LogParseProgress>? progress,
            CancellationToken cancellationToken)
        {
            Started.SetResult();
            return _completion.Task;
        }

        public void Complete(ChartLogSeriesLoadResult result) =>
            _completion.SetResult(result);
    }

    private static ChartLogSeriesLoadResult CompletedResultWithSources(
        IEnumerable<SelectedSignal> selectedSignals)
    {
        var selected = selectedSignals.FirstOrDefault() ??
            new SelectedSignal(
                0x100,
                CanFrameFormat.Standard,
                "Message",
                "Signal",
                "unit",
                "#2563EB",
                true);
        return new ChartLogSeriesLoadResult(
            new[]
            {
                new ChartSeriesSource(
                    new SignalTimeSeries(
                        selected,
                        new[] { 0d, 1d },
                        new[] { 1d, 2d }))
            },
            new LogParseSummary(
                LogParseStatus.Completed,
                1,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                false),
            new SignalDecodingSummary(
                1,
                0,
                Array.Empty<uint>(),
                0,
                Array.Empty<SelectedSignal>(),
                new[] { new ObservedMessageKey(selected.MessageId, selected.MessageFormat) }));
    }
}
