using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class LogTimestampResolverTests
{
    [Test]
    public async Task CsvParserAndPreviewUseTheSameAbsoluteTimeline()
    {
        var path = WriteCsv("time,id,dlc,data\n10,100,1,11\n15,100,1,12\n");
        var end = new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local);
        File.SetLastWriteTime(path, end);
        var template = Template(CsvTimestampFormat.RelativeNumber);
        var frames = new List<CanFrame>();

        await new CsvLogFrameParser().ParseAsync(
            new LogParseRequest(path, template),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });
        var preview = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(
                frames.Select(frame => frame.TimestampSeconds),
                Is.EqualTo(preview.Rows.Select(row => row.Frame.TimestampSeconds)));
            Assert.That(
                frames[^1].TimestampSeconds,
                Is.EqualTo(LogTimestampResolver.ToUnixSeconds(new DateTimeOffset(end))).Within(0.001));
        });
    }

    [Test]
    public async Task AscWithoutHeaderUsesFileWriteTimeAsEnd()
    {
        var path = WriteCsv("10.000 1 100 Rx d 1 11\n15.000 1 100 Rx d 1 12\n");
        var end = new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local);
        File.SetLastWriteTime(path, end);
        var frames = new List<CanFrame>();

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });

        Assert.Multiple(() =>
        {
            Assert.That(frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                Is.EqualTo(5).Within(0.001));
            Assert.That(frames[^1].TimestampSeconds,
                Is.EqualTo(LogTimestampResolver.ToUnixSeconds(new DateTimeOffset(end))).Within(0.001));
        });
    }

    [Test]
    public async Task AscWithoutDateUsesCumulativeRelativeTimeAsFileEnd()
    {
        var path = WriteCsv(
            "base dec timestamps relative\n" +
            "0.500 Start of measurement\n" +
            "1.000 1 291 Rx d 1 17\n" +
            "0.250 1 291 Rx r\n" +
            "0.125 1 ErrorFrame\n" +
            "0.750 CANFD 1 Rx 291 0 0 1 1 18\n" +
            "0.500 1 291 Rx d 1 18\n");
        var end = new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local);
        File.SetLastWriteTime(path, end);
        var frames = new List<CanFrame>();

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });

        Assert.Multiple(() =>
        {
            Assert.That(frames, Has.Count.EqualTo(3));
            Assert.That(
                frames[^1].TimestampSeconds - frames[0].TimestampSeconds,
                Is.EqualTo(1.625).Within(0.001));
            Assert.That(
                frames[^1].TimestampSeconds,
                Is.EqualTo(LogTimestampResolver.ToUnixSeconds(new DateTimeOffset(end))).Within(0.001));
        });
    }

    [Test]
    public async Task AscWithoutDateUsesDeclaredDecimalBaseWhenFindingFileEnd()
    {
        var path = WriteCsv(
            "base dec timestamps absolute\n" +
            "10.000 1 291 Rx d 1 254\n" +
            "15.000 1 291 Rx d 1 255\n");
        var end = new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local);
        File.SetLastWriteTime(path, end);
        var frames = new List<CanFrame>();

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });

        Assert.Multiple(() =>
        {
            Assert.That(frames, Has.Count.EqualTo(2));
            Assert.That(frames[0].Data[0], Is.EqualTo(254));
            Assert.That(frames[1].Data[0], Is.EqualTo(255));
            Assert.That(
                frames[^1].TimestampSeconds,
                Is.EqualTo(LogTimestampResolver.ToUnixSeconds(new DateTimeOffset(end))).Within(0.001));
        });
    }

    [Test]
    public async Task AscAbsoluteSecondsOfDayUsesDateWithoutAddingHeaderClockTwice()
    {
        var path = WriteCsv(
            "date Wed Aug 19 05:00:19 PM 2026\n" +
            "base hex timestamps absolute\n" +
            "66707.150900 1 333 Rx d 1 12\n" +
            "66707.254900 1 336 Rx d 1 00\n");
        var frames = new List<CanFrame>();

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });

        var expected = LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(
                new DateTime(2026, 8, 19, 18, 31, 47, 150)
                    .AddTicks(9000)));

        Assert.Multiple(() =>
        {
            Assert.That(frames, Has.Count.EqualTo(2));
            Assert.That(frames[0].TimestampSeconds, Is.EqualTo(expected).Within(0.000_001));
            Assert.That(
                frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                Is.EqualTo(0.104).Within(0.000_001));
        });
    }

    [Test]
    public async Task AscAbsoluteSecondsOfDayAdvancesDateAcrossMidnight()
    {
        var path = WriteCsv(
            "date Fri Aug 14 11:59:59 PM 2026\n" +
            "base hex timestamps absolute\n" +
            "86399.500000 1 333 Rx d 1 12\n" +
            "0.500000 1 333 Rx d 1 13\n");
        var frames = new List<CanFrame>();

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });

        Assert.Multiple(() =>
        {
            Assert.That(frames, Has.Count.EqualTo(2));
            Assert.That(frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                Is.EqualTo(1d).Within(0.000_001));
        });
    }

    [Test]
    public async Task StandardAscAbsoluteTimestampRemainsOffsetFromHeaderTime()
    {
        var path = WriteCsv(
            "date Wed Aug 19 01:00:00 AM 2026\n" +
            "base hex timestamps absolute\n" +
            "no internal events logged\n" +
            "25200.000000 1 333 Rx d 1 12\n");
        CanFrame? frame = null;

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (parsed, _) =>
            {
                frame = parsed;
                return ValueTask.CompletedTask;
            });

        var expected = LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(
                new DateTime(2026, 8, 19, 8, 0, 0)));

        Assert.That(frame, Is.Not.Null);
        Assert.That(frame!.TimestampSeconds, Is.EqualTo(expected).Within(0.000_001));
    }

    [Test]
    public void RelativeCsvUsesFileWriteTimeAsEndAndKeepsElapsedDistance()
    {
        var path = WriteCsv("time,id,dlc,data\n10,100,1,11\n15,100,1,12\n");
        var end = new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local);
        File.SetLastWriteTime(path, end);
        var template = Template(CsvTimestampFormat.RelativeNumber);
        var resolver = LogTimestampResolver.ForCsv(path, template, Encoding.UTF8);

        var first = resolver.ResolveCsv(10);
        var last = resolver.ResolveCsv(15);

        Assert.Multiple(() =>
        {
            Assert.That(last - first, Is.EqualTo(5).Within(0.001));
            Assert.That(last, Is.EqualTo(LogTimestampResolver.ToUnixSeconds(new DateTimeOffset(end))).Within(0.001));
        });
    }

    [Test]
    public void TimeOfDayCsvAdvancesDateAtMidnight()
    {
        var path = WriteCsv("time,id,dlc,data\n23:59:59.000,100,1,11\n00:00:01.000,100,1,12\n");
        File.SetLastWriteTime(path, new DateTime(2026, 8, 14, 1, 0, 0, DateTimeKind.Local));
        var template = Template(CsvTimestampFormat.TimeOfDayText) with
        {
            TimestampPattern = @"hh\:mm\:ss\.fff"
        };
        var resolver = LogTimestampResolver.ForCsv(path, template, Encoding.UTF8);

        var first = resolver.ResolveCsv(23 * 3600 + 59 * 60 + 59);
        var second = resolver.ResolveCsv(1);

        Assert.That(second - first, Is.EqualTo(2).Within(0.001));
    }

    [Test]
    public void AscHeaderDefinesAbsoluteStart()
    {
        var path = WriteCsv("date Fri Aug 14 12:00:00 PM 2026\n10.000 1 100 Rx d 1 11\n");
        var resolver = LogTimestampResolver.ForAsc(path, Encoding.UTF8);

        Assert.That(resolver.TrySetAscHeader("date Fri Aug 14 12:00:00 PM 2026"), Is.True);
        var timestamp = resolver.ResolveAsc(10);
        var expected = LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(new DateTime(2026, 8, 14, 12, 0, 10)));
        Assert.That(timestamp, Is.EqualTo(expected).Within(0.001));
    }

    [TestCase("date Fri Aug 14 23:05:06 2026", 0)]
    [TestCase("date Fri Aug 14 23:05:06.789 2026", 789)]
    [TestCase("date Fri Aug 14 11:05:06.789 PM 2026", 789)]
    public void AscHeaderSupportsTwentyFourHourAndMillisecondFormats(
        string header,
        int milliseconds)
    {
        var path = WriteCsv($"{header}\n10.000 1 100 Rx d 1 11\n");
        var resolver = LogTimestampResolver.ForAsc(path, Encoding.UTF8);

        Assert.That(resolver.TrySetAscHeader(header), Is.True);
        var timestamp = resolver.ResolveAsc(10);
        var expected = LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(
                new DateTime(2026, 8, 14, 23, 5, 16, milliseconds)));

        Assert.That(timestamp, Is.EqualTo(expected).Within(0.001));
    }

    [Test]
    public void AscHeaderIgnoresLocalizedWeekdayToken()
    {
        var path = WriteCsv("date Sam Sep 30 15:06:13.191 2017\n0.500 1 100 Rx d 1 11\n");
        var resolver = LogTimestampResolver.ForAsc(path, Encoding.UTF8);

        Assert.That(
            resolver.TrySetAscHeader("date Sam Sep 30 15:06:13.191 2017"),
            Is.True);
        var timestamp = resolver.ResolveAsc(0.5);
        var expected = LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(
                new DateTime(2017, 9, 30, 15, 6, 13, 691)));

        Assert.That(timestamp, Is.EqualTo(expected).Within(0.001));
    }

    private static CsvTemplate Template(CsvTimestampFormat timestampFormat) =>
        new(
            "test",
            CsvFileEncoding.Utf8,
            ",",
            1,
            new CsvColumnMappings(1, 2, 3, 4),
            timestampFormat,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes);

    private static string WriteCsv(string content)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"timestamp-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }
}
