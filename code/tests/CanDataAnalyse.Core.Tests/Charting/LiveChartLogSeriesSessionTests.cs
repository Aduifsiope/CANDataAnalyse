using System.Text;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Tests.Charting;

public sealed class LiveChartLogSeriesSessionTests
{
    [Test]
    public async Task InitialLoadConsumesMultipleBatches()
    {
        var path = WriteAsc(string.Concat(Enumerable.Repeat("0.1 1 100 Rx d 1 14\n", 5000)));
        try
        {
            var session = new LiveChartLogSeriesSession(Database(Signal("Speed", 0, 8)),
                new LogParseRequest(path), new[] { Selected("Speed") });
            var result = await session.LoadExistingAsync();
            Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(5000));
            Assert.That(result.TailPosition, Is.EqualTo(new FileInfo(path).Length));
        }
        finally { File.Delete(path); }
    }
    [Test]
    public async Task Initial_load_matches_offline_generation_sources()
    {
        var path = WriteAsc(
            """
            0.000000 1 100 Rx d 1 0A
            0.100000 1 100 Rx d 1 14
            """ + Environment.NewLine);
        var database = Database(Signal("Speed", 0, 8));
        var selected = new[] { Selected("Speed") };
        try
        {
            var offline = await new ChartLogSeriesLoader().LoadAsync(
                database,
                new LogParseRequest(path),
                selected);
            var live = new LiveChartLogSeriesSession(
                database,
                new LogParseRequest(path),
                selected);

            var liveResult = await live.LoadExistingAsync();

            Assert.Multiple(() =>
            {
                Assert.That(liveResult.Sources.Single().Series.Timestamps,
                    Is.EqualTo(offline.Sources.Single().Series.Timestamps));
                Assert.That(liveResult.Sources.Single().Series.Values,
                    Is.EqualTo(offline.Sources.Single().Series.Values));
                Assert.That(liveResult.ParseSummary.DataFrames,
                    Is.EqualTo(offline.ParseSummary.DataFrames));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Initial_load_buffers_incomplete_trailing_line_for_tail_reader()
    {
        var path = WriteAsc("0.000000 1 100 Rx d 1 0A\n0.100000 1 100 Rx d 1");
        var database = Database(Signal("Speed", 0, 8));
        var selected = new[] { Selected("Speed") };
        try
        {
            var live = new LiveChartLogSeriesSession(
                database,
                new LogParseRequest(path),
                selected);

            var result = await live.LoadExistingAsync();

            Assert.Multiple(() =>
            {
                Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(1));
                Assert.That(result.Sources.Single().Series.Values, Is.EqualTo(new[] { 10d }));
                Assert.That(result.PendingTailText, Is.EqualTo("0.100000 1 100 Rx d 1"));
                Assert.That(result.TailPosition, Is.EqualTo(new FileInfo(path).Length));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Initial_load_does_not_decode_split_gbk_tail_text()
    {
        var template = new CsvTemplate(
            "GBK follow",
            CsvFileEncoding.Gbk,
            ",",
            HeaderRowCount: 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding("GBK");
        var complete = encoding.GetBytes("0.000,100,1,0A\n");
        var partial = encoding.GetBytes("方向");
        var path = WriteBytes(complete.Concat(partial[..^1]).ToArray());
        var database = Database(Signal("Speed", 0, 8));
        try
        {
            var live = new LiveChartLogSeriesSession(
                database,
                new LogParseRequest(path, template),
                new[] { Selected("Speed") });

            var result = await live.LoadExistingAsync();

            Assert.Multiple(() =>
            {
                Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(1));
                Assert.That(result.PendingTailBytes, Is.Not.Empty);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Append_frames_adds_samples_without_replacing_existing_samples()
    {
        var database = Database(Signal("Speed", 0, 8));
        var live = new LiveChartLogSeriesSession(
            database,
            new LogParseRequest("sample.asc"),
            new[] { Selected("Speed") });

        live.AppendLines(new[] { "0.000000 1 100 Rx d 1 0A" });
        var result = live.AppendLines(new[] { "0.100000 1 100 Rx d 1 14" });

        Assert.Multiple(() =>
        {
            Assert.That(RelativeTimes(result.Sources.Single().Series.Timestamps),
                Is.EqualTo(new[] { 0d, 0.1d }).Within(0.000001));
            Assert.That(result.Sources.Single().Series.Values,
                Is.EqualTo(new[] { 10d, 20d }));
        });
    }

    [Test]
    public void Append_frames_can_return_only_follow_window_samples()
    {
        var database = Database(Signal("Speed", 0, 8));
        var live = new LiveChartLogSeriesSession(
            database,
            new LogParseRequest("sample.asc"),
            new[] { Selected("Speed") });

        live.AppendLines(new[]
        {
            "0.000000 1 100 Rx d 1 0A",
            "50.000000 1 100 Rx d 1 14"
        });
        var result = live.AppendLines(
            new[] { "100.000000 1 100 Rx d 1 1E" },
            TimeSpan.FromSeconds(60));

        Assert.Multiple(() =>
        {
            Assert.That(RelativeTimes(result.Sources.Single().Series.Timestamps),
                Is.EqualTo(new[] { 0d, 50d }));
            Assert.That(result.Sources.Single().Series.Values,
                Is.EqualTo(new[] { 20d, 30d }));
            Assert.That(result.ParseSummary.DataFrames, Is.EqualTo(3));
        });
    }

    [Test]
    public void Full_result_remains_available_after_windowed_follow_result()
    {
        var database = Database(Signal("Speed", 0, 8));
        var live = new LiveChartLogSeriesSession(
            database,
            new LogParseRequest("sample.asc"),
            new[] { Selected("Speed") });

        live.AppendLines(new[]
        {
            "0.000000 1 100 Rx d 1 0A",
            "50.000000 1 100 Rx d 1 14",
            "100.000000 1 100 Rx d 1 1E"
        }, TimeSpan.FromSeconds(60));
        var result = live.BuildCurrentResult(displayWindow: null);

        Assert.That(RelativeTimes(result.Sources.Single().Series.Timestamps),
            Is.EqualTo(new[] { 0d, 50d, 100d }));
    }

    [Test]
    public async Task RelativeTimeBaseRemainsLockedWhenFileWriteTimeChanges()
    {
        var path = WriteAsc("0.000000 1 100 Rx d 1 0A\n");
        try
        {
            File.SetLastWriteTime(path, new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local));
            var live = new LiveChartLogSeriesSession(
                Database(Signal("Speed", 0, 8)),
                new LogParseRequest(path),
                new[] { Selected("Speed") });
            await live.LoadExistingAsync();

            File.SetLastWriteTime(path, new DateTime(2026, 8, 15, 12, 0, 0, DateTimeKind.Local));
            var result = live.AppendLines(new[] { "1.000000 1 100 Rx d 1 14" });

            Assert.That(RelativeTimes(result.Sources.Single().Series.Timestamps),
                Is.EqualTo(new[] { 0d, 1d }).Within(0.000001));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static double[] RelativeTimes(IReadOnlyList<double> timestamps)
    {
        var origin = timestamps[0];
        return timestamps.Select(timestamp => timestamp - origin).ToArray();
    }

    [Test]
    public void Append_updates_unknown_id_and_decode_failure_diagnostics()
    {
        var database = Database(Signal("TooLarge", 16, 8));
        var live = new LiveChartLogSeriesSession(
            database,
            new LogParseRequest("sample.asc"),
            new[] { Selected("TooLarge") });

        var result = live.AppendLines(new[]
        {
            "0.000000 1 200 Rx d 1 0A",
            "0.100000 1 100 Rx d 1 14"
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.DecodingSummary.UnknownFrameCount, Is.EqualTo(1));
            Assert.That(result.DecodingSummary.DecodeFailureCount, Is.EqualTo(1));
            Assert.That(result.Sources.Single().Series.Values, Is.Empty);
        });
    }

    private static string WriteAsc(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.asc");
        File.WriteAllText(path, content);
        return path;
    }

    private static string WriteBytes(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        File.WriteAllBytes(path, content);
        return path;
    }

    private static CanDatabase Database(params CanSignalDefinition[] signals) =>
        new(new[]
        {
            new CanMessageDefinition(
                0x100,
                CanFrameFormat.Standard,
                "Message",
                8,
                "ECU",
                signals)
        });

    private static CanSignalDefinition Signal(string name, int startBit, int length) =>
        new(
            name,
            startBit,
            length,
            SignalByteOrder.Intel,
            false,
            1,
            0,
            0,
            255,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

    private static SelectedSignal Selected(string name) =>
        new(
            0x100,
            CanFrameFormat.Standard,
            "Message",
            name,
            string.Empty,
            "#2563EB",
            true);
}
