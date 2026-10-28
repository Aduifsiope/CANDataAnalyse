using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class LogRecordEventTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp() { directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task CsvEventsRetainExplicitlyMappedChannelAndTransmitDirection()
    {
        var path = Path.Combine(directory, "mapped-metadata.csv");
        await File.WriteAllTextAsync(path, "1.0000001,100,1,05,2,Tx\n");
        var template = new CsvTemplate("Mapped metadata", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4, Channel: 5, Direction: 6),
            CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var events = new List<LogRecordEvent>();
        var summary = await new CsvLogFrameParser().ParseEventsAsync(new(path, template),
            (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        var record = events.Single();
        Assert.Multiple(() =>
        {
            Assert.That(summary.ErrorLines, Is.Zero);
            Assert.That(record.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(record.TimestampSeconds, Is.EqualTo(1.0000001m));
            Assert.That(record.Source.FirstLine, Is.EqualTo(1));
            Assert.That(record.Frame!.Channel, Is.EqualTo(2));
            Assert.That(record.Frame.Direction, Is.EqualTo(CanFrameDirection.Transmit));
        });
    }

    [TestCase("1", "rx", 1, CanFrameDirection.Receive)]
    [TestCase("0", " TX ", 0, CanFrameDirection.Transmit)]
    [TestCase("", "", null, CanFrameDirection.Unknown)]
    [TestCase("2", "vendor-unknown", 2, CanFrameDirection.Unknown)]
    [TestCase("CAN2", "接收", 2, CanFrameDirection.Receive)]
    [TestCase("1", "发送", 1, CanFrameDirection.Transmit)]
    [TestCase("1", "Receive", 1, CanFrameDirection.Receive)]
    [TestCase("2", "Transmit", 2, CanFrameDirection.Transmit)]
    public async Task CsvMappedMetadataKeepsKnownValuesWithoutInventingUnknownOnes(string channel, string direction,
        int? expectedChannel, CanFrameDirection expectedDirection)
    {
        var path = Path.Combine(directory, "metadata-variants.csv");
        await File.WriteAllTextAsync(path, $"1,100,1,05,{channel},{direction}\n");
        var template = new CsvTemplate("Mapped metadata", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4, Channel: 5, Direction: 6),
            CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var events = new List<LogRecordEvent>();
        var summary = await new CsvLogFrameParser().ParseEventsAsync(new(path, template),
            (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        Assert.That(summary.ErrorLines, Is.Zero);
        Assert.That(events.Single().Frame!.Channel, Is.EqualTo(expectedChannel));
        Assert.That(events.Single().Frame!.Direction, Is.EqualTo(expectedDirection));
    }

    [Test]
    public async Task CsvUnmappedMetadataRemainsUnknownEvenWhenUnusedColumnsLookLikeCanMetadata()
    {
        var path = Path.Combine(directory, "unmapped-metadata.csv");
        await File.WriteAllTextAsync(path, "1,100,1,05,2,Tx\n");
        var template = new CsvTemplate("Unmapped metadata", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var events = new List<LogRecordEvent>();
        await new CsvLogFrameParser().ParseEventsAsync(new(path, template),
            (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        Assert.That(events.Single().Frame!.Channel, Is.Null);
        Assert.That(events.Single().Frame!.Direction, Is.EqualTo(CanFrameDirection.Unknown));
    }

    [Test]
    public async Task AscEventsRetainExactTimeSameTimestampOrderAndPhysicalLocation()
    {
        var path = Path.Combine(directory, "boundary.asc");
        await File.WriteAllTextAsync(path, """
            date Mon Oct 12 10:00:00 2026
            base hex timestamps absolute
            internal events logged
            1.0000000 2 101 Rx d 1 01
            1.1000000 1 100 Tx d 1 01
            1.1000000 2 101 Rx d 1 02
            """);
        var events = new List<LogRecordEvent>();
        await new AscLogFrameParser().ParseEventsAsync(new(path), (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        var frames = events.Where(e => e.Kind == IncrementalLogLineParseKind.DataFrame).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(frames.Select(f => f.TimestampSeconds), Is.EqualTo(new decimal?[] { 1m, 1.1m, 1.1m }));
            Assert.That(frames.Select(f => f.Source.FirstLine), Is.EqualTo(new long[] { 4, 5, 6 }));
            Assert.That(frames.Select(f => f.Source.RecordNumber), Is.EqualTo(new long[] { 4, 5, 6 }));
            Assert.That(frames[1].Frame!.Direction, Is.EqualTo(CanFrameDirection.Transmit));
            Assert.That(frames[0].Frame!.Channel, Is.EqualTo(2));
            Assert.That(frames[0].Source.RawRecord, Does.Contain("1.0000000"));
            Assert.That(frames.All(f => f.IssueCode is null), Is.True);
        });
    }

    [Test]
    public async Task CsvEventsRetainUnixSubMicrosecondTimeAndMultilineSourceRange()
    {
        var path = Path.Combine(directory, "boundary.csv");
        await File.WriteAllTextAsync(path, "1700000000.0000001,101,1,01,\"first\nsecond\"\n1700000000.1000001,100,1,01,ok\n");
        var template = new CsvTemplate("Test", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            CsvTimestampFormat.UnixTimestamp, CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var events = new List<LogRecordEvent>();
        var summary = await new CsvLogFrameParser().ParseEventsAsync(new(path, template),
            (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Count.EqualTo(2));
            Assert.That(events[0].TimestampSeconds, Is.EqualTo(1700000000.0000001m));
            Assert.That(events[1].TimestampSeconds - events[0].TimestampSeconds, Is.EqualTo(0.1m));
            Assert.That(events[0].Source.FirstLine, Is.EqualTo(1));
            Assert.That(events[0].Source.LastLine, Is.EqualTo(2));
            Assert.That(events[1].Source.RecordNumber, Is.EqualTo(2));
            Assert.That(events[1].Source.FirstLine, Is.EqualTo(3));
            Assert.That(summary.TotalLines, Is.EqualTo(3));
            Assert.That(summary.ErrorLines, Is.Zero);
        });
    }

    [TestCase("0.0000001", true, TestName = "SourceTime100nsIsExact")]
    [TestCase("0.00000000000000000000000000001", false, TestName = "SourceTimeBelowDecimalResolutionIsNotRoundedToZero")]
    [TestCase("1.12345678901234567890123456789", false, TestName = "SourceTimeExtraSignificantDigitIsNotRounded")]
    public async Task AscPrecisionLimitsAreReportedNotHidden(string timestamp, bool exact)
    {
        var path = Path.Combine(directory, "precision.asc");
        await File.WriteAllTextAsync(path, "base hex timestamps absolute\n" + timestamp + " 1 100 Rx d 1 01\n");
        var events = new List<LogRecordEvent>();
        await new AscLogFrameParser().ParseEventsAsync(new(path), (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        var frame = events.Single(e => e.Kind == IncrementalLogLineParseKind.DataFrame);
        Assert.That(frame.TimestampSeconds.HasValue, Is.EqualTo(exact));
        Assert.That(frame.IssueCode, Is.EqualTo(exact ? null : "TIME_PRECISION_UNSUPPORTED"));
    }

    [TestCase("0.0200000 CAN 1 Status: active", IncrementalLogLineParseKind.IgnoredLine, TestName = "B22_InternalEventContributesRelativeDelta")]
    [TestCase("0.0200000 1 101 Rx r 1", IncrementalLogLineParseKind.RemoteFrame, TestName = "B22_RtrContributesRelativeDelta")]
    [TestCase("0.0200000 1 ErrorFrame", IncrementalLogLineParseKind.ErrorFrame, TestName = "B22_ErrorFrameContributesRelativeDelta")]
    [TestCase("0.0200000 CANFD 1 Rx 101 0 0 1 1 01", IncrementalLogLineParseKind.DataFrame, TestName = "B22_FdContributesRelativeDelta")]
    public async Task RelativeAscIncludesTimedNonTargetEvents(string middle, IncrementalLogLineParseKind kind)
    {
        var path = Path.Combine(directory, "relative.asc");
        await File.WriteAllTextAsync(path, "base hex timestamps relative\n0.0100000 1 100 Rx d 1 00\n" + middle + "\n0.0300000 1 100 Rx d 1 01\n");
        var events = new List<LogRecordEvent>();
        await new AscLogFrameParser().ParseEventsAsync(new(path), (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        Assert.That(events[2].Kind, Is.EqualTo(kind));
        Assert.That(events[2].TimestampSeconds, Is.EqualTo(0.03m));
        Assert.That(events[3].TimestampSeconds, Is.EqualTo(0.06m));
    }

    [TestCase(CsvTimestampFormat.DateTimeText, "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", "2026-10-12T10:00:00.0000001+08:00", "2026-10-12T10:00:00.1000001+08:00", "0.1", TestName = "B23_DateTimeRetains100nsBoundary")]
    [TestCase(CsvTimestampFormat.TimeOfDayText, "HH:mm:ss.fff", "23:59:59.950", "00:00:00.050", "0.1", TestName = "B23_TimeOfDayCrossMidnight")]
    [TestCase(CsvTimestampFormat.RelativeNumber, "SSS.fffuuu", "001.000001", "001.100001", "0.1", TestName = "B23_RelativePatternRetainsFraction")]
    public async Task CsvTimeFormsPreserveIndependentExactDifferences(CsvTimestampFormat format, string pattern,
        string first, string second, string difference)
    {
        var path = Path.Combine(directory, "time.csv");
        await File.WriteAllTextAsync(path, $"{first},100,1,00\n{second},100,1,01\n");
        var template = new CsvTemplate("Test", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), format, CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes, TimestampPattern: pattern);
        var events = new List<LogRecordEvent>();
        await new CsvLogFrameParser().ParseEventsAsync(new(path, template), (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        Assert.That(events[1].TimestampSeconds - events[0].TimestampSeconds,
            Is.EqualTo(decimal.Parse(difference, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(events.All(e => e.IssueCode is null), Is.True);
    }

    [Test]
    public async Task CsvIntervalsAccumulateRemoteRowsWithoutLosingPrecision()
    {
        var path = Path.Combine(directory, "interval.csv");
        await File.WriteAllTextAsync(path, "0.0100001,100,1,00,data\n0.0200001,101,0,,remote\n0.0300001,100,1,01,data\n");
        var template = new CsvTemplate("Test", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4, FrameKind: 5),
            CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes, TimestampValueMode: CsvTimestampValueMode.Interval);
        var events = new List<LogRecordEvent>();
        await new CsvLogFrameParser().ParseEventsAsync(new(path, template), (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        Assert.That(events[1].Kind, Is.EqualTo(IncrementalLogLineParseKind.RemoteFrame));
        Assert.That(events[2].TimestampSeconds, Is.EqualTo(0.0600003m));
    }

    [TestCase(false, TestName = "B21_AscRelativeAccumulationCannotRoundTinyDelta")]
    [TestCase(true, TestName = "B21_CsvIntervalAccumulationCannotRoundTinyDelta")]
    public async Task UnrepresentableAccumulatedTimeStaysUnknown(bool csv)
    {
        var path = Path.Combine(directory, csv ? "sum.csv" : "sum.asc");
        var template = new CsvTemplate("Test", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes,
            TimestampValueMode: CsvTimestampValueMode.Interval);
        const string delta = "0.0000000000000000000000000001";
        await File.WriteAllTextAsync(path, csv
            ? $"8,100,1,00\n{delta},100,1,01\n0.1,100,1,02\n"
            : $"base hex timestamps relative\n8 1 100 Rx d 1 00\n{delta} 1 100 Rx d 1 01\n0.1 1 100 Rx d 1 02\n");
        var events = new List<LogRecordEvent>();
        ILogEventParser parser = csv ? new CsvLogFrameParser() : new AscLogFrameParser();
        await parser.ParseEventsAsync(new(path, csv ? template : null),
            (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        var frames = events.Where(e => e.Kind == IncrementalLogLineParseKind.DataFrame).ToArray();
        Assert.That(frames[0].TimestampSeconds, Is.EqualTo(8m));
        Assert.That(frames[1].TimestampSeconds, Is.Null);
        Assert.That(frames[1].IssueCode, Is.EqualTo("TIME_PRECISION_UNSUPPORTED"));
        Assert.That(frames[2].TimestampSeconds, Is.Null);
        Assert.That(frames[2].IssueCode, Is.EqualTo("TIME_PRECISION_UNSUPPORTED"));
    }

    [TestCase(1024 * 1024, true, TestName = "B26_CsvLogicalRecordExactlyAtLimit")]
    [TestCase(1024 * 1024 + 1, false, TestName = "B26_CsvLogicalRecordAfterLimit")]
    public async Task CompletedMultilineRecordCannotBypassResourceLimit(int length, bool accepted)
    {
        const string prefix = "1,100,1,01,\"";
        var path = Path.Combine(directory, "limit.csv");
        var record = prefix + new string('a', length - prefix.Length - 2) + "\n\"";
        Assert.That(record.Length, Is.EqualTo(length));
        await File.WriteAllTextAsync(path, record + "\n");
        var template = new CsvTemplate("Test", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var events = new List<LogRecordEvent>();
        async Task Parse() => await new CsvLogFrameParser().ParseEventsAsync(new(path, template),
            (item, _) => { events.Add(item); return ValueTask.CompletedTask; });
        if (accepted)
        {
            await Parse();
            Assert.That(events, Has.Count.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(events[0].Source.LastLine, Is.EqualTo(2));
        }
        else
        {
            var exception = Assert.ThrowsAsync<InvalidDataException>(Parse);
            Assert.That(exception!.Message, Is.EqualTo("CSV_RECORD_RESOURCE_LIMIT"));
            Assert.That(events, Is.Empty);
        }
    }
}
