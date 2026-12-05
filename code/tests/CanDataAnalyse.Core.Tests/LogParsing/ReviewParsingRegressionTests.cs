using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class ReviewParsingRegressionTests
{
    [Test]
    public async Task PreCanceledAscDoesNotOpenOrScanTheFile()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".asc");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var summary = await new AscLogFrameParser().ParseAsync(new(missing),
            (_, _) => throw new AssertionException("Canceled parsing must not publish frames"), cancellationToken: cancellation.Token);
        Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Canceled));
        Assert.Throws<OperationCanceledException>(() => LogTimestampResolver.ForAsc(missing, Encoding.UTF8, cancellation.Token));
    }

    [TestCase("d")]
    [TestCase("D")]
    [TestCase("d d")]
    public void HexDlcThirteenIsNotConfusedWithOptionalDataMarker(string dlc)
    {
        var result = new AscIncrementalLogLineParser().ParseLine(
            $"0.1 CANFD 1 Rx 123 0 0 {dlc} 32 " + string.Join(' ', Enumerable.Repeat("00", 32)));
        Assert.That(result.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
        Assert.That(result.Frame!.DlcCode, Is.EqualTo(13));
    }

    [TestCase("远程帧")]
    [TestCase("错误帧")]
    public void NonDataFramesAdvanceTimeOfDayRollover(string kind)
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { HeaderRowCount = 0 };
        var parser = new CsvIncrementalLogLineParser(template, LogTimestampResolver.ForCsv(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv"), template, Encoding.UTF8));
        var first = parser.ParseLine("1,接收,01:00:00.000.0,123,标准帧,数据帧,1,00");
        var nonData = parser.ParseLine($"2,接收,23:59:59.000.0,123,标准帧,{kind},0,");
        Assert.That(nonData.Kind, Is.AnyOf(IncrementalLogLineParseKind.RemoteFrame, IncrementalLogLineParseKind.ErrorFrame));
        var last = parser.ParseLine("3,接收,00:00:01.000.0,123,标准帧,数据帧,1,00");
        Assert.That(last.Frame!.TimestampSeconds - first.Frame!.TimestampSeconds, Is.EqualTo(82801).Within(0.0001));
    }

    [Test]
    public void MissingColumnMappingsAreTemplateValidationErrors()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Columns = null! };
        Assert.Throws<CsvTemplateValidationException>(template.Validate);
    }

    [TestCase("2026-9-5 14:05:12.123")]
    [TestCase("2026-11-17 14:05:12.123")]
    public void UnpaddedCalendarTokensWorkWithMicroseconds(string timestamp)
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { HeaderRowCount = 0,
            TimestampFormat = CsvTimestampFormat.DateTimeText, TimestampPattern = "yyyy-M-d HH:mm:ss.uuu" };
        var result = new CsvIncrementalLogLineParser(template, captureEvidence: true)
            .ParseLine($"1,接收,{timestamp},123,标准帧,数据帧,1,00");
        Assert.That(result.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
        Assert.That(result.SourceTimestampSeconds, Is.Not.Null);
    }
}
