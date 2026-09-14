using System.Diagnostics;
using System.Security.Cryptography;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class CanFdLocalRegressionTests
{
    private const long ExpectedAscSize = 111_824_903;
    private const string ExpectedAscSha256 =
        "619B3A1DE6D7DFDCA3B2C378B4685D251E0F667434AC8661C7042B298E3E5A43";
    private const long ExpectedDbcSize = 71_759;
    private const string ExpectedDbcSha256 =
        "359936C10EE3630B8BF8E434CCBFFAA2B772ED5F43806FE8825BEC2023611751";
    private const long ExpectedCanFdFrames = 474_509;

    [Test]
    [Explicit]
    [Category("M21ALocal")]
    public async Task LoadsMandatoryCanFdSampleAndBuildsBoundarySignalCurves()
    {
        var sampleRoot = FindSampleRoot();
        var dbcPath = Path.Combine(sampleRoot, "CANFD_TEST_DBC.dbc");
        var ascPath = Path.Combine(sampleRoot, "CANFD_TEST_FILE.asc");
        AssertSampleIdentity(ascPath, ExpectedAscSize, ExpectedAscSha256);
        AssertSampleIdentity(dbcPath, ExpectedDbcSize, ExpectedDbcSha256);

        var dbc = new DbcParserLibAdapter().ParseFile(dbcPath);
        var crossBoundaryMessage = dbc.Database.Messages.Single(candidate =>
            candidate.Id == 0x5140 &&
            candidate.Format == CanFrameFormat.Extended);
        var crossBoundarySignal = crossBoundaryMessage.Signals.Single(candidate =>
            candidate.Name == "VCDM_VehPitchAg");
        var tailMessage = dbc.Database.Messages.Single(candidate =>
            candidate.Id == 0x4140 &&
            candidate.Format == CanFrameFormat.Extended);
        var tailSignal = tailMessage.Signals.Single(candidate =>
            candidate.Name == "VCDM_41_Chks");
        var selected = new[]
        {
            Select(crossBoundaryMessage, crossBoundarySignal, "#1f77b4"),
            Select(tailMessage, tailSignal, "#dc2626")
        };

        var stopwatch = Stopwatch.StartNew();
        var result = await new ChartLogSeriesLoader().LoadAsync(
            dbc.Database,
            new LogParseRequest(ascPath),
            selected);
        var minimumTimestamp = result.Sources.Min(source =>
            source.Series.Timestamps.First());
        var maximumTimestamp = result.Sources.Max(source =>
            source.Series.Timestamps.Last());
        var display = new ChartDisplayDataBuilder().Build(
            result.Sources,
            new ChartViewport(minimumTimestamp, maximumTimestamp, 1_920));
        stopwatch.Stop();

        var process = Process.GetCurrentProcess();
        process.Refresh();
        TestContext.Progress.WriteLine(
            $"M21A core sample: {stopwatch.Elapsed}; peak working set: " +
            $"{process.PeakWorkingSet64 / 1024d / 1024d:F1} MiB");

        Assert.Multiple(() =>
        {
            Assert.That(dbc.Diagnostics.Any(diagnostic =>
                diagnostic.Severity == DbcDiagnosticSeverity.Error), Is.False);
            Assert.That(crossBoundaryMessage.Dlc, Is.EqualTo(64));
            Assert.That(crossBoundaryMessage.ProtocolRule.RequiredProtocol,
                Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(crossBoundarySignal.StartBit, Is.EqualTo(59));
            Assert.That(crossBoundarySignal.Length, Is.EqualTo(12));
            Assert.That(tailSignal.StartBit, Is.EqualTo(511));
            Assert.That(result.ParseSummary.ClassicDataFrames, Is.EqualTo(0));
            Assert.That(result.ParseSummary.CanFdDataFrames,
                Is.EqualTo(ExpectedCanFdFrames));
            Assert.That(result.ParseSummary.ErrorLines, Is.EqualTo(0));
            Assert.That(result.DecodingSummary.ProtocolMismatchFrameCount, Is.EqualTo(0));
            Assert.That(result.Sources, Has.Count.EqualTo(2));
            Assert.That(result.Sources.All(source => source.Series.Values.Count > 0),
                Is.True);
            Assert.That(display.Diagnostics, Is.Empty);
            Assert.That(display.Series, Has.Count.EqualTo(2));
            Assert.That(display.Series.All(series =>
                series.RealTimes.Count == series.Source.Series.Timestamps.Count),
                Is.True,
                "The complete real sample arrays must reach chart generation.");
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromMinutes(2)));
            Assert.That(process.PeakWorkingSet64, Is.GreaterThan(0));
        });
    }

    [Test]
    [Explicit]
    [Category("M21ALocal")]
    public async Task MandatoryCanFdSampleRespondsToCancellation()
    {
        var ascPath = Path.Combine(FindSampleRoot(), "CANFD_TEST_FILE.asc");
        using var cancellation = new CancellationTokenSource();
        var consumedFrames = 0;
        var stopwatch = Stopwatch.StartNew();

        var summary = await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(ascPath),
            (_, _) =>
            {
                consumedFrames++;
                if (consumedFrames == 2_048)
                {
                    cancellation.Cancel();
                }

                return ValueTask.CompletedTask;
            },
            cancellationToken: cancellation.Token);

        stopwatch.Stop();
        TestContext.Progress.WriteLine(
            $"M21A cancellation: {stopwatch.Elapsed}; frames before stop: " +
            $"{consumedFrames:N0}");

        Assert.Multiple(() =>
        {
            Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Canceled));
            Assert.That(consumedFrames, Is.EqualTo(2_048));
            Assert.That(summary.CanFdDataFrames, Is.EqualTo(2_048));
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        });
    }

    [Test]
    [Explicit]
    [Category("M21ALocal")]
    public async Task ScreenshotSignalsMatchEveryRawCanFdSample()
    {
        var sampleRoot = FindSampleRoot();
        var dbcPath = Path.Combine(sampleRoot, "CANFD_TEST_DBC.dbc");
        var ascPath = Path.Combine(sampleRoot, "CANFD_TEST_FILE.asc");
        AssertSampleIdentity(ascPath, ExpectedAscSize, ExpectedAscSha256);
        AssertSampleIdentity(dbcPath, ExpectedDbcSize, ExpectedDbcSha256);

        var database = new DbcParserLibAdapter().ParseFile(dbcPath).Database;
        var authMessage = database.Messages.Single(candidate =>
            candidate.Id == 0x4740 &&
            candidate.Format == CanFrameFormat.Extended);
        var seatMessage = database.Messages.Single(candidate =>
            candidate.Id == 0x5140 &&
            candidate.Format == CanFrameFormat.Extended);
        var authSignals = new[]
        {
            authMessage.Signals.Single(signal => signal.Name == "VCDM_AuthChallenge0"),
            authMessage.Signals.Single(signal => signal.Name == "VCDM_AuthChallenge1"),
            authMessage.Signals.Single(signal => signal.Name == "VCDM_AuthChallenge2")
        };
        var seatSignal = seatMessage.Signals.Single(signal =>
            signal.Name == "VCDM_SeatSnsrFctSetFb");
        var selections = authSignals
            .Select((signal, index) => Select(
                authMessage,
                signal,
                index switch
                {
                    0 => "#dc2626",
                    1 => "#059669",
                    _ => "#9333ea"
                }))
            .Append(Select(seatMessage, seatSignal, "#65a30d"))
            .ToArray();

        var raw = ScanScreenshotSignalFrames(ascPath);
        var result = await new ChartLogSeriesLoader().LoadAsync(
            database,
            new LogParseRequest(ascPath),
            selections);
        var sources = result.Sources.ToDictionary(source =>
            source.Series.Signal.SignalName,
            StringComparer.Ordinal);
        var display = new ChartDisplayDataBuilder().Build(
            result.Sources,
            new ChartViewport(
                result.Sources.Min(source => source.Series.Timestamps[0]),
                result.Sources.Max(source => source.Series.Timestamps[^1]),
                raw.SeatTimes.Count));
        var displayed = display.Series.ToDictionary(series =>
            series.Source.Series.Signal.SignalName,
            StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(
                authSignals.Select(signal =>
                    (signal.StartBit, signal.Length, signal.ByteOrder, signal.Factor, signal.Offset)),
                Is.EqualTo(new[]
                {
                    (7, 8, SignalByteOrder.Motorola, 1d, 0d),
                    (15, 8, SignalByteOrder.Motorola, 1d, 0d),
                    (23, 8, SignalByteOrder.Motorola, 1d, 0d)
                }));
            Assert.That(
                (seatSignal.StartBit,
                    seatSignal.Length,
                    seatSignal.ByteOrder,
                    seatSignal.Factor,
                    seatSignal.Offset),
                Is.EqualTo((1, 2, SignalByteOrder.Motorola, 1d, 0d)));
            Assert.That(raw.AuthTimes, Has.Count.EqualTo(29));
            Assert.That(raw.AuthTimes.Count(time => time <= 3_450.889616d),
                Is.EqualTo(26));
            Assert.That(CountTimeClusters(raw.AuthTimes, 2d),
                Is.EqualTo(new[] { 3, 3, 5, 5, 5, 5, 3 }));
            Assert.That(raw.AuthValues.All(values => values.All(value => value == 0d)),
                Is.True);
            Assert.That(raw.SeatTimes, Has.Count.EqualTo(158_150));
            Assert.That(raw.SeatValues.All(value => value == 1d), Is.True);
            Assert.That(result.ParseSummary.CanFdDataFrames,
                Is.EqualTo(ExpectedCanFdFrames));
            Assert.That(result.ParseSummary.ErrorLines, Is.EqualTo(0));
            Assert.That(result.DecodingSummary.ProtocolMismatchFrameCount,
                Is.EqualTo(0));
            Assert.That(display.Diagnostics, Is.Empty);
        });

        for (var index = 0; index < authSignals.Length; index++)
        {
            var signalName = authSignals[index].Name;
            var source = sources[signalName].Series;
            AssertRelativeTimesMatch(raw.AuthTimes, source.Timestamps, signalName);
            AssertValuesMatch(raw.AuthValues[index], source.Values, signalName);
            Assert.That(displayed[signalName].RealTimes,
                Has.Count.EqualTo(raw.AuthTimes.Count),
                $"{signalName} must keep every real sample in chart data.");
            Assert.That(displayed[signalName].RealValues,
                Is.EqualTo(source.Values),
                $"{signalName} chart values must equal decoded real samples.");
            Assert.That(displayed[signalName].LineValues.Count(double.IsNaN),
                Is.EqualTo(6),
                $"{signalName} must break the line between its seven sample clusters.");
        }

        var seatSeries = sources[seatSignal.Name].Series;
        AssertRelativeTimesMatch(raw.SeatTimes, seatSeries.Timestamps, seatSignal.Name);
        AssertValuesMatch(raw.SeatValues, seatSeries.Values, seatSignal.Name);
        Assert.That(displayed[seatSignal.Name].RealTimes,
            Has.Count.EqualTo(raw.SeatTimes.Count),
            "The chart must receive every real seat-sensor sample.");
        Assert.That(displayed[seatSignal.Name].RealValues,
            Is.EqualTo(seatSeries.Values),
            "The chart seat-sensor values must equal decoded real samples.");
    }

    private static SelectedSignal Select(
        CanMessageDefinition message,
        CanSignalDefinition signal,
        string color) =>
        new(
            message.Id,
            message.Format,
            message.Name,
            signal.Name,
            signal.Unit,
            color,
            true);

    private static void AssertSampleIdentity(
        string path,
        long expectedSize,
        string expectedSha256)
    {
        Assert.That(new FileInfo(path).Length, Is.EqualTo(expectedSize));
        using var stream = File.OpenRead(path);
        Assert.That(
            Convert.ToHexString(SHA256.HashData(stream)),
            Is.EqualTo(expectedSha256));
    }

    private static RawScreenshotSignalSamples ScanScreenshotSignalFrames(string path)
    {
        var authTimes = new List<double>();
        var authValues = new[]
        {
            new List<double>(),
            new List<double>(),
            new List<double>()
        };
        var seatTimes = new List<double>();
        var seatValues = new List<double>();

        // This intentionally bypasses the ASC parser and signal decoder so the
        // regression compares production output with the raw sample text.
        foreach (var line in File.ReadLines(path))
        {
            if (!line.Contains(" 4740x ", StringComparison.Ordinal) &&
                !line.Contains(" 5140x ", StringComparison.Ordinal))
            {
                continue;
            }

            var tokens = line.Split(
                [' ', '\t'],
                StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 13 ||
                !double.TryParse(
                    tokens[0],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var timestamp))
            {
                throw new AssertionException($"Unexpected CAN FD sample line: {line}");
            }

            if (tokens[3] == "4740x")
            {
                authTimes.Add(timestamp);
                for (var index = 0; index < authValues.Length; index++)
                {
                    authValues[index].Add(Convert.ToByte(tokens[10 + index], 16));
                }
            }
            else if (tokens[3] == "5140x")
            {
                seatTimes.Add(timestamp);
                seatValues.Add(Convert.ToByte(tokens[10], 16) & 0b11);
            }
        }

        return new RawScreenshotSignalSamples(
            authTimes,
            authValues,
            seatTimes,
            seatValues);
    }

    private static int[] CountTimeClusters(
        IReadOnlyList<double> timestamps,
        double maximumGapSeconds)
    {
        if (timestamps.Count == 0)
        {
            return Array.Empty<int>();
        }

        var clusters = new List<int>();
        var currentCount = 1;
        for (var index = 1; index < timestamps.Count; index++)
        {
            if (timestamps[index] - timestamps[index - 1] > maximumGapSeconds)
            {
                clusters.Add(currentCount);
                currentCount = 0;
            }

            currentCount++;
        }

        clusters.Add(currentCount);
        return clusters.ToArray();
    }

    private static void AssertRelativeTimesMatch(
        IReadOnlyList<double> expected,
        IReadOnlyList<double> actual,
        string signalName)
    {
        Assert.That(actual, Has.Count.EqualTo(expected.Count),
            $"{signalName} sample count differs from the raw ASC frame count.");
        for (var index = 0; index < expected.Count; index++)
        {
            var expectedOffset = expected[index] - expected[0];
            var actualOffset = actual[index] - actual[0];
            Assert.That(actualOffset, Is.EqualTo(expectedOffset).Within(1e-6),
                $"{signalName} timestamp differs at sample {index}.");
        }
    }

    private static void AssertValuesMatch(
        IReadOnlyList<double> expected,
        IReadOnlyList<double> actual,
        string signalName)
    {
        Assert.That(actual, Has.Count.EqualTo(expected.Count),
            $"{signalName} value count differs from the raw ASC frame count.");
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.That(actual[index], Is.EqualTo(expected[index]),
                $"{signalName} value differs at sample {index}.");
        }
    }

    private static string FindSampleRoot()
    {
        var current = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "assets", "canfd-samples");
            if (File.Exists(Path.Combine(candidate, "CANFD_TEST_FILE.asc")) &&
                File.Exists(Path.Combine(candidate, "CANFD_TEST_DBC.dbc")))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("找不到 M21A CAN FD 本地回归样本。");
    }

    private sealed record RawScreenshotSignalSamples(
        IReadOnlyList<double> AuthTimes,
        IReadOnlyList<double>[] AuthValues,
        IReadOnlyList<double> SeatTimes,
        IReadOnlyList<double> SeatValues);
}
