using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Tests.Charting;

public sealed class ChartSampleIntegrationTests
{
    private static readonly double[] ExpectedTimes = { 0, 0.5, 1, 4, 5 };

    [Test]
    public async Task MixedClassicAndCanFdLogProducesUnifiedChartSeriesAndProtocolDiagnostics()
    {
        var testDirectory = Path.Combine(
            Path.GetTempPath(),
            $"can-data-analyse-m21a-{Guid.NewGuid():N}");
        Directory.CreateDirectory(testDirectory);
        try
        {
            var dbcPath = Path.Combine(testDirectory, "mixed.dbc");
            var ascPath = Path.Combine(testDirectory, "mixed.asc");
            await File.WriteAllTextAsync(
                dbcPath,
                """
                BO_ 256 ClassicMessage: 8 ECU
                 SG_ ClassicValue : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 257 CanFdMessage: 12 ECU
                 SG_ CanFdValue : 64|8@1+ (1,0) [0|255] "" ECU
                BA_DEF_ BO_ "VFrameFormat" ENUM "StandardCAN","ExtendedCAN","StandardCAN_FD","ExtendedCAN_FD";
                BA_ "VFrameFormat" BO_ 256 0;
                BA_ "VFrameFormat" BO_ 257 2;
                """);
            await File.WriteAllTextAsync(
                ascPath,
                """
                base hex  timestamps absolute
                0.000000 1 100 Rx d 8 0A 00 00 00 00 00 00 00
                0.500000 CANFD 1 Rx 101 1 0 9 12 00 00 00 00 00 00 00 00 2A 00 00 00
                0.750000 1 101 Rx d 8 FF 00 00 00 00 00 00 00
                """);

            var dbc = new DbcParserLibAdapter().ParseFile(dbcPath);
            var selected = dbc.Database.Messages.Select(message =>
            {
                var signal = message.Signals.Single();
                return new SelectedSignal(
                    message.Id,
                    message.Format,
                    message.Name,
                    signal.Name,
                    signal.Unit,
                    "#1f77b4",
                    true);
            }).ToArray();

            var result = await new ChartLogSeriesLoader().LoadAsync(
                dbc.Database,
                new LogParseRequest(ascPath),
                selected);

            Assert.Multiple(() =>
            {
                Assert.That(dbc.Diagnostics.Any(diagnostic =>
                    diagnostic.Severity == DbcDiagnosticSeverity.Error), Is.False);
                Assert.That(result.ParseSummary.ClassicDataFrames, Is.EqualTo(2));
                Assert.That(result.ParseSummary.CanFdDataFrames, Is.EqualTo(1));
                Assert.That(result.ParseSummary.CanFdBitRateSwitchFrames, Is.EqualTo(1));
                Assert.That(result.DecodingSummary.ProtocolMismatchFrameCount, Is.EqualTo(1));
                Assert.That(result.DecodingSummary.UnknownFrameCount, Is.EqualTo(0));
                Assert.That(
                    result.Sources.Single(source =>
                        source.Series.Signal.SignalName == "ClassicValue").Series.Values,
                    Is.EqualTo(new[] { 10d }));
                Assert.That(
                    result.Sources.Single(source =>
                        source.Series.Signal.SignalName == "CanFdValue").Series.Values,
                    Is.EqualTo(new[] { 42d }));
            });
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Test]
    public async Task AscAndCsvSamplesProduceExpectedChartSeries()
    {
        var sampleDirectory = FindRepositoryDirectory("assets", "chart-samples");
        var database = new DbcParserLibAdapter()
            .ParseFile(Path.Combine(sampleDirectory, "chart-sample.dbc"))
            .Database;

        var ascResult = await LoadAsync(
            database,
            Path.Combine(sampleDirectory, "chart-sample.asc"),
            null);
        var csvResult = await LoadAsync(
            database,
            Path.Combine(sampleDirectory, "chart-sample.csv"),
            new CsvTemplateSerializer().Load(
                Path.Combine(sampleDirectory, "chart-sample.cantemplate")));
        var asc = ascResult.Sources.Select(source => source.Series).ToArray();
        var csv = csvResult.Sources.Select(source => source.Series).ToArray();

        AssertExpectedSeries(asc);
        AssertExpectedSeries(csv);

        foreach (var signalName in new[] { "VehicleSpeed", "CoolantTemperature", "DriveState" })
        {
            var ascSeries = asc.Single(series => series.Signal.SignalName == signalName);
            var csvSeries = csv.Single(series => series.Signal.SignalName == signalName);
            Assert.Multiple(() =>
            {
                Assert.That(RelativeTimes(csvSeries.Timestamps),
                    Is.EqualTo(RelativeTimes(ascSeries.Timestamps)), signalName);
                Assert.That(csvSeries.Values, Is.EqualTo(ascSeries.Values), signalName);
            });
        }

        var speed = ascResult.Sources.Single(
            source => source.Series.Signal.SignalName == "VehicleSpeed");
        var state = ascResult.Sources.Single(
            source => source.Series.Signal.SignalName == "DriveState");
        var speedOrigin = speed.Series.Timestamps[0];
        var display = new ChartDisplayDataBuilder().Build(
            new[] { speed },
            new ChartViewport(speedOrigin, speedOrigin + 5, 500));
        var displayedSpeed = display.Series.Single();
        var stateCursor = new ChartDisplayDataBuilder().FindNearestSample(
            state,
            state.Series.Timestamps[0] + 4);

        Assert.Multiple(() =>
        {
            Assert.That(RelativeTimes(displayedSpeed.RealTimes), Is.EqualTo(ExpectedTimes));
            Assert.That(displayedSpeed.RealValues, Is.EqualTo(new[] { 0, 12.3, 25.5, 40, 20 }));
            Assert.That(
                RelativeTimes(displayedSpeed.LineTimes),
                Is.EqualTo(new[] { 0, 0.5, 1, 3, 3, 4, 5 }));
            Assert.That(
                displayedSpeed.LineValues,
                Is.EqualTo(new[]
                {
                    0, 12.3, 25.5, 25.5, double.NaN, 40, 20
                }));
            Assert.That(stateCursor, Is.Not.Null);
            Assert.That(stateCursor!.ValueText, Is.EqualTo("2"));
            Assert.That(stateCursor!.EnumText, Is.EqualTo("Fault"));
        });
    }

    private static async Task<ChartLogSeriesLoadResult> LoadAsync(
        CanDatabase database,
        string logPath,
        CsvTemplate? template)
    {
        var selected = new[]
        {
            Select(database, "VehicleSpeed", "#2563EB"),
            Select(database, "CoolantTemperature", "#DC2626"),
            Select(database, "DriveState", "#16A34A")
        };
        var result = await new ChartLogSeriesLoader().LoadAsync(
            database,
            new LogParseRequest(logPath, template),
            selected);

        Assert.Multiple(() =>
        {
            Assert.That(result.ParseSummary.Status, Is.EqualTo(LogParseStatus.Completed));
            Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(5));
            Assert.That(result.ParseSummary.ErrorLines, Is.EqualTo(0));
            Assert.That(result.DecodingSummary.DecodeFailureCount, Is.EqualTo(0));
            Assert.That(result.DecodingSummary.MissingSignals, Is.Empty);
        });

        return result;
    }

    private static void AssertExpectedSeries(IReadOnlyList<SignalTimeSeries> series)
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                RelativeTimes(series.Single(item => item.Signal.SignalName == "VehicleSpeed").Timestamps),
                Is.EqualTo(ExpectedTimes));
            Assert.That(
                series.Single(item => item.Signal.SignalName == "VehicleSpeed").Values,
                Is.EqualTo(new[] { 0, 12.3, 25.5, 40, 20 }));
            Assert.That(
                series.Single(item => item.Signal.SignalName == "CoolantTemperature").Values,
                Is.EqualTo(new[] { 20, 21, 22, 30, 25 }));
            Assert.That(
                series.Single(item => item.Signal.SignalName == "DriveState").Values,
                Is.EqualTo(new[] { 0, 1, 1, 2, 0 }));
        });
    }

    private static double[] RelativeTimes(IReadOnlyList<double> timestamps)
    {
        var origin = timestamps[0];
        return timestamps.Select(timestamp => timestamp - origin).ToArray();
    }

    private static SelectedSignal Select(
        CanDatabase database,
        string signalName,
        string color)
    {
        var message = database.Messages.Single(message => message.Id == 0x123);
        var signal = message.Signals.Single(signal => signal.Name == signalName);
        return new SelectedSignal(
            message.Id,
            message.Format,
            message.Name,
            signal.Name,
            signal.Unit,
            color,
            true);
    }

    private static string FindRepositoryDirectory(params string[] relativeSegments)
    {
        var current = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                new[] { current.FullName }.Concat(relativeSegments).ToArray());
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Repository directory not found: {Path.Combine(relativeSegments)}");
    }
}
