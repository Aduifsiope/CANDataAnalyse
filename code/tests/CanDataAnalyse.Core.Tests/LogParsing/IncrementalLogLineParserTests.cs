using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class IncrementalLogLineParserTests
{
    [Test]
    public void Asc_incremental_parser_matches_batch_classification_for_data_remote_error_and_invalid_lines()
    {
        var parser = new AscIncrementalLogLineParser();

        var data = parser.ParseLine("0.100000 1 123 Rx d 2 11 22");
        var extended = parser.ParseLine("0.200000 1 18FF50E5x Tx d 1 AA");
        var remote = parser.ParseLine("0.300000 1 123 Rx r 8");
        var errorFrame = parser.ParseLine("0.400000 1 ErrorFrame");
        var invalid = parser.ParseLine("0.500000 1 123 Rx d 2 11");
        var ignored = parser.ParseLine("base hex timestamps absolute");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(data.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(data.Frame!.TimestampSeconds, Is.EqualTo(0).Within(0.000001));
            Assert.That(data.Frame.Id, Is.EqualTo(0x123));
            Assert.That(data.Frame.Format, Is.EqualTo(CanFrameFormat.Standard));
            Assert.That(data.Frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));

            Assert.That(extended.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(extended.Frame!.TimestampSeconds, Is.EqualTo(0.1).Within(0.000001));
            Assert.That(extended.Frame.Id, Is.EqualTo(0x18FF50E5));
            Assert.That(extended.Frame.Format, Is.EqualTo(CanFrameFormat.Extended));

            Assert.That(remote.Kind, Is.EqualTo(IncrementalLogLineParseKind.RemoteFrame));
            Assert.That(errorFrame.Kind, Is.EqualTo(IncrementalLogLineParseKind.ErrorFrame));
            Assert.That(invalid.Kind, Is.EqualTo(IncrementalLogLineParseKind.ErrorLine));
            Assert.That(ignored.Kind, Is.EqualTo(IncrementalLogLineParseKind.IgnoredLine));

            Assert.That(summary.TotalLines, Is.EqualTo(6));
            Assert.That(summary.DataFrames, Is.EqualTo(2));
            Assert.That(summary.RemoteFrames, Is.EqualTo(1));
            Assert.That(summary.ErrorFrames, Is.EqualTo(1));
            Assert.That(summary.ErrorLines, Is.EqualTo(1));
            Assert.That(summary.IgnoredLines, Is.EqualTo(1));
            Assert.That(summary.ClassicDataFrames, Is.EqualTo(2));
            Assert.That(summary.CanFdDataFrames, Is.EqualTo(0));
        });
    }

    [Test]
    public void Asc_incremental_parser_reads_vector_can_fd_layouts_and_attributes()
    {
        var parser = new AscIncrementalLogLineParser();

        var vector = parser.ParseLine(
            "0.100000 CANFD 2 Rx 18DAF110x Frame_Name 1 0 f 64 " +
            string.Join(' ', Enumerable.Range(0, 64).Select(value => value.ToString("X2"))));
        var alternate = parser.ParseLine(
            "0.200000 CANFD 4 5140x Tx 0 1 d 9 12 00 01 02 03 04 05 06 07 08 09 0A 0B");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(vector.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(vector.Frame!.Protocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(vector.Frame.Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(vector.Frame.Channel, Is.EqualTo(2));
            Assert.That(vector.Frame.Direction, Is.EqualTo(CanFrameDirection.Receive));
            Assert.That(vector.Frame.DlcCode, Is.EqualTo(15));
            Assert.That(vector.Frame.DataLength, Is.EqualTo(64));
            Assert.That(vector.Frame.BitRateSwitch, Is.True);
            Assert.That(vector.Frame.ErrorStateIndicator, Is.False);

            Assert.That(alternate.Frame!.Id, Is.EqualTo(0x5140));
            Assert.That(alternate.Frame.Direction, Is.EqualTo(CanFrameDirection.Transmit));
            Assert.That(alternate.Frame.DlcCode, Is.EqualTo(9));
            Assert.That(alternate.Frame.DataLength, Is.EqualTo(12));
            Assert.That(alternate.Frame.BitRateSwitch, Is.False);
            Assert.That(alternate.Frame.ErrorStateIndicator, Is.True);

            Assert.That(summary.DataFrames, Is.EqualTo(2));
            Assert.That(summary.ClassicDataFrames, Is.EqualTo(0));
            Assert.That(summary.CanFdDataFrames, Is.EqualTo(2));
            Assert.That(summary.CanFdBitRateSwitchFrames, Is.EqualTo(1));
            Assert.That(summary.CanFdErrorStateIndicatorFrames, Is.EqualTo(1));
        });
    }

    [Test]
    public void Invalid_can_fd_row_does_not_discard_adjacent_valid_frames()
    {
        var parser = new AscIncrementalLogLineParser();

        var classic = parser.ParseLine("0.100000 1 123 Rx d 1 11");
        var invalidFd = parser.ParseLine(
            "0.200000 CANFD 1 Rx 456 1 0 9 8 00 01 02 03 04 05 06 07");
        var validFd = parser.ParseLine(
            "0.300000 CANFD 1 Rx 456 1 0 9 12 00 01 02 03 04 05 06 07 08 09 0A 0B");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(classic.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(invalidFd.Kind, Is.EqualTo(IncrementalLogLineParseKind.ErrorLine));
            Assert.That(validFd.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(summary.ClassicDataFrames, Is.EqualTo(1));
            Assert.That(summary.CanFdDataFrames, Is.EqualTo(1));
            Assert.That(summary.ErrorLines, Is.EqualTo(1));
        });
    }

    [Test]
    public void Can_fd_payload_like_extra_tokens_are_not_accepted_as_timing_tail()
    {
        var parser = new AscIncrementalLogLineParser();

        var result = parser.ParseLine(
            "0.100000 CANFD 1 Rx 123 1 0 8 8 " +
            "00 01 02 03 04 05 06 07 " +
            "08 09 0A 0B 0C 0D 0E");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(result.Kind, Is.EqualTo(IncrementalLogLineParseKind.ErrorLine));
            Assert.That(summary.DataFrames, Is.EqualTo(0));
            Assert.That(summary.ErrorLines, Is.EqualTo(1));
        });
    }

    [Test]
    public void Structured_seven_field_timing_tail_is_valid_for_short_can_fd_frames()
    {
        var parser = new AscIncrementalLogLineParser();

        var result = parser.ParseLine(
            "0.100000 CANFD 1 Rx 123 1 0 8 8 " +
            "00 01 02 03 04 05 06 07 " +
            "120 64 1000 00000000 00000000 00000000 00000000");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(result.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(result.Frame!.DataLength, Is.EqualTo(8));
            Assert.That(summary.CanFdDataFrames, Is.EqualTo(1));
            Assert.That(summary.ErrorLines, Is.EqualTo(0));
        });
    }

    [Test]
    public void Csv_incremental_parser_matches_batch_parser_for_template_rows()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8
        };
        var parser = new CsvIncrementalLogLineParser(template);

        var header = parser.ParseLine("序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据");
        var first = parser.ParseLine("1,接收,13:01:27.906.0,0x00000241,标准帧,数据帧,0x02,11 22");
        var second = parser.ParseLine("2,接收,13:01:28.006.0,0x00000242,标准帧,数据帧,0x02,33 44");
        var invalid = parser.ParseLine("3,接收,13:01:28.106.0,0x00000243,标准帧,数据帧,0x02,55");
        var remote = parser.ParseLine("4,接收,13:01:28.206.0,0x00000244,标准帧,远程帧,0x08,");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(header.Kind, Is.EqualTo(IncrementalLogLineParseKind.IgnoredLine));
            Assert.That(first.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
            Assert.That(first.Frame!.TimestampSeconds, Is.EqualTo(0).Within(0.000001));
            Assert.That(first.Frame.Id, Is.EqualTo(0x241));
            Assert.That(first.Frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
            Assert.That(first.Frame.Direction, Is.EqualTo(CanFrameDirection.Receive));
            Assert.That(second.Frame!.TimestampSeconds, Is.EqualTo(0.1).Within(0.000001));
            Assert.That(invalid.Kind, Is.EqualTo(IncrementalLogLineParseKind.ErrorLine));
            Assert.That(remote.Kind, Is.EqualTo(IncrementalLogLineParseKind.RemoteFrame));
            Assert.That(summary.TotalLines, Is.EqualTo(5));
            Assert.That(summary.DataFrames, Is.EqualTo(2));
            Assert.That(summary.ErrorLines, Is.EqualTo(1));
            Assert.That(summary.IgnoredLines, Is.EqualTo(1));
            Assert.That(summary.RemoteFrames, Is.EqualTo(1));
        });
    }

    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("-Infinity")]
    public void Incremental_parser_rejects_nan_and_infinity_timestamps(string timestamp)
    {
        var parser = new AscIncrementalLogLineParser();

        var result = parser.ParseLine($"{timestamp} 1 123 Rx d 1 11");
        var summary = parser.BuildSummary(LogParseStatus.Completed);

        Assert.Multiple(() =>
        {
            Assert.That(result.Kind, Is.EqualTo(IncrementalLogLineParseKind.ErrorLine));
            Assert.That(summary.DataFrames, Is.EqualTo(0));
            Assert.That(summary.ErrorLines, Is.EqualTo(1));
        });
    }
}
