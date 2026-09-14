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
}
