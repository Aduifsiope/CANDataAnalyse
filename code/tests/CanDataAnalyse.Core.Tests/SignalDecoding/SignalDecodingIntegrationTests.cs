using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;
using System.Diagnostics;

namespace CanDataAnalyse.Core.Tests.SignalDecoding;

public sealed class SignalDecodingIntegrationTests
{
    [Test]
    public void DecodesOnlyTheActiveSingleLevelMultiplexBranch()
    {
        var dbcPath = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.dbc");
        File.WriteAllText(dbcPath, """
            BO_ 256 CellUpload: 8 ECU
             SG_ FrameSequence M : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ HeaderValue m0 : 8|8@1+ (1,0) [0|255] "" ECU
             SG_ CellVoltage m1 : 8|16@1+ (1,0) [0|65535] "mV" ECU
            SG_MUL_VAL_ 256 CellVoltage FrameSequence 1-255;
            """);

        try
        {
            var database = new DbcParserLibAdapter().ParseFile(dbcPath).Database;
            var selected = new[]
            {
                Select(database, 0x100, "HeaderValue"),
                Select(database, 0x100, "CellVoltage"),
            };
            var decoder = new SelectedSignalFrameDecoder(database, selected);

            decoder.ProcessFrame(CanFrame.CreateDataFrame(0, 0x100, CanFrameFormat.Standard,
                new byte[] { 0, 42, 0 }));
            decoder.ProcessFrame(CanFrame.CreateDataFrame(1, 0x100, CanFrameFormat.Standard,
                new byte[] { 1, 0x68, 0x10 }));
            decoder.ProcessFrame(CanFrame.CreateDataFrame(2, 0x100, CanFrameFormat.Standard,
                new byte[] { 2, 0x69, 0x10 }));

            var result = decoder.BuildResult();
            Assert.Multiple(() =>
            {
                Assert.That(result.Series.Single(series => series.Signal.SignalName == "HeaderValue").Values,
                    Is.EqualTo(new[] { 42d }));
                Assert.That(result.Series.Single(series => series.Signal.SignalName == "CellVoltage").Values,
                    Is.EqualTo(new[] { 4200d, 4201d }));
                Assert.That(result.Summary.DecodeFailureCount, Is.Zero);
            });
        }
        finally
        {
            File.Delete(dbcPath);
        }
    }

    [Test]
    public void DecodesMotorolaSignalFromParsedMinimalDbc()
    {
        var dbcPath = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.dbc");
        File.WriteAllText(
            dbcPath,
            """
            VERSION ""
            NS_ :
            BS_:
            BU_: ECU
            BO_ 291 MotorMessage: 8 ECU
             SG_ Motorola : 7|8@0+ (1,0) [0|255] "" ECU
            """);

        try
        {
            var database = new DbcParserLibAdapter().ParseFile(dbcPath).Database;
            var selected = Select(database, 0x123, "Motorola");
            var decoder = new SelectedSignalFrameDecoder(database, new[] { selected });

            decoder.ProcessFrame(CanFrame.CreateDataFrame(
                0,
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 0xAB }));
            var result = decoder.BuildResult();

            Assert.Multiple(() =>
            {
                Assert.That(result.Series.Single().Values, Is.EqualTo(new[] { 171d }));
                Assert.That(result.Summary.DecodeFailureCount, Is.EqualTo(0));
                Assert.That(result.Summary.MissingSignals, Is.Empty);
            });
        }
        finally
        {
            File.Delete(dbcPath);
        }
    }

    [Test]
    [Explicit("Parses the repository's approximately 205 MiB ASC sample.")]
    public async Task DecodesSelectedSignalsFromRepositorySamples()
    {
        var dbcPath = FindRepositoryFile("assets", "temp.dbc");
        var ascPath = FindRepositoryFile("assets", "temp.asc");
        var database = new DbcParserLibAdapter().ParseFile(dbcPath).Database;
        var selected = new[]
        {
            Select(database, 0x201, "SOC"),
            Select(database, 0x201, "PackVoltage"),
            Select(database, 0x241, "Volt"),
            Select(database, 0x241, "max_Allow_Chg"),
            new SelectedSignal(
                0x201,
                CanFrameFormat.Standard,
                "BMS1",
                "MissingDefinition",
                string.Empty,
                "#000000",
                true)
        };
        var decoder = new SelectedSignalFrameDecoder(database, selected);
        var stopwatch = Stopwatch.StartNew();

        var parseSummary = await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(ascPath),
            (frame, _) =>
            {
                decoder.ProcessFrame(frame);
                return ValueTask.CompletedTask;
            });
        var result = decoder.BuildResult();
        stopwatch.Stop();

        TestContext.Progress.WriteLine(
            $"Decoded {parseSummary.DataFrames:N0} frames into " +
            $"{result.Series.Sum(series => series.Values.Count):N0} selected samples " +
            $"in {stopwatch.Elapsed.TotalSeconds:F2} seconds.");

        Assert.Multiple(() =>
        {
            Assert.That(parseSummary.Status, Is.EqualTo(LogParseStatus.Completed));
            Assert.That(result.Summary.TotalFrames, Is.EqualTo(parseSummary.DataFrames));
            Assert.That(result.Summary.UnknownFrameCount, Is.GreaterThan(0));
            Assert.That(result.Summary.UnknownCanIds, Is.Not.Empty);
            Assert.That(
                result.Summary.MissingSignals.Select(signal => signal.SignalName),
                Does.Contain("MissingDefinition"));
        });

        foreach (var series in result.Series.Where(
                     series => series.Signal.SignalName != "MissingDefinition"))
        {
            Assert.Multiple(() =>
            {
                Assert.That(series.Values, Is.Not.Empty, series.Signal.SignalName);
                Assert.That(series.Timestamps.Count, Is.EqualTo(series.Values.Count));
                Assert.That(series.Timestamps.All(double.IsFinite), Is.True);
                Assert.That(series.Values.All(double.IsFinite), Is.True);
            });
        }
    }

    private static SelectedSignal Select(CanDatabase database, uint id, string signalName)
    {
        var message = database.Messages.Single(message =>
            message.Id == id &&
            message.Format == CanFrameFormat.Standard);
        var signal = message.Signals.Single(signal => signal.Name == signalName);

        return new SelectedSignal(
            message.Id,
            message.Format,
            message.Name,
            signal.Name,
            signal.Unit,
            "#1f77b4",
            true);
    }

    private static string FindRepositoryFile(params string[] relativeSegments)
    {
        var current = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                new[] { current.FullName }.Concat(relativeSegments).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Repository file not found: {Path.Combine(relativeSegments)}");
    }
}
