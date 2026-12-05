using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvPreviewParserTests
{
    [Test]
    public void ParseFileHandlesQuotedFieldsAndNormalizesRelativeTime()
    {
        var path = WriteUtf8Csv(
            """
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,"接,收",13:01:27.906.0,0x241,标准帧,数据帧,0x02,"48 03"
            2,接收,13:01:28.006.0,0x800,扩展帧,数据帧,2,"AA BB"
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Encoding = CsvFileEncoding.Utf8 };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.SuccessCount, Is.EqualTo(2));
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(result.Rows[0].Frame.TimestampSeconds, Is.GreaterThan(1_500_000_000));
            Assert.That(result.Rows[0].Direction, Is.EqualTo("接,收"));
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(0x241));
            Assert.That(result.Rows[0].Frame.Data, Is.EqualTo(new byte[] { 0x48, 0x03 }));
            Assert.That(
                result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
                Is.EqualTo(0.1).Within(0.000001));
            Assert.That(result.Rows[1].Frame.Format, Is.EqualTo(CanFrameFormat.Extended));
        });
    }

    [Test]
    public void ParseFileReportsFieldFailuresAndLimitsDetails()
    {
        var rows = Enumerable.Range(1, 25)
            .Select(index => $"{index},接收,bad-time,0x241,标准帧,数据帧,0x01,GG");
        var path = WriteUtf8Csv(
            "序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据" + Environment.NewLine +
            string.Join(Environment.NewLine, rows));
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Encoding = CsvFileEncoding.Utf8 };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.AttemptedRowCount, Is.EqualTo(25));
            Assert.That(result.SuccessCount, Is.Zero);
            Assert.That(result.FailureCount, Is.EqualTo(25));
            Assert.That(result.Failures, Has.Count.EqualTo(20));
            Assert.That(result.Failures[0].FieldName, Is.EqualTo("时间戳"));
            Assert.That(result.Failures[0].RawValue, Is.EqualTo("bad-time"));
            Assert.That(result.Failures[0].OriginalText, Does.Contain("0x241"));
        });
    }

    [Test]
    public void ParseFileSkipsBlankRowsLikeTemplateMatching()
    {
        var path = WriteUtf8Csv(
            "Time,ID,DLC,Data" + Environment.NewLine +
            Environment.NewLine +
            "0,0x241,1,11");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber
        };

        var match = new CsvTemplateMatchValidator().Validate(path, template);
        var preview = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(match.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(preview.AttemptedRowCount, Is.EqualTo(1));
            Assert.That(preview.SuccessCount, Is.EqualTo(1));
            Assert.That(preview.FailureCount, Is.Zero);
        });
    }

    [Test]
    public void ParseFileTreatsValidRemoteFramesAsParsedInsteadOfFailures()
    {
        var path = WriteUtf8Csv(
            "Time,ID,Kind,DLC,Data" + Environment.NewLine +
            "0,0x241,remote,0," + Environment.NewLine +
            "1,0x241,data,1,11");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 4,
                Data: 5,
                FrameKind: 3),
            TimestampFormat = CsvTimestampFormat.RelativeNumber
        };

        var match = new CsvTemplateMatchValidator().Validate(path, template);
        var preview = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(match.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(preview.SuccessCount, Is.EqualTo(2));
            Assert.That(preview.FailureCount, Is.Zero);
            Assert.That(preview.Rows, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void ParseFileLetsNonDataRowsAdvanceTheSharedTimeOfDayTimeline()
    {
        var path = WriteUtf8Csv(
            "Time,ID,Kind,DLC,Data" + Environment.NewLine +
            "01:00:00.000,0x241,data,1,11" + Environment.NewLine +
            "23:59:59.000,0x241,remote,0," + Environment.NewLine +
            "00:00:01.000,0x241,data,1,12");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 4,
                Data: 5,
                FrameKind: 3),
            TimestampFormat = CsvTimestampFormat.TimeOfDayText,
            TimestampPattern = @"hh\:mm\:ss\.fff",
        };

        var preview = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(preview.SuccessCount, Is.EqualTo(3));
            Assert.That(preview.Rows, Has.Count.EqualTo(2));
            Assert.That(
                preview.Rows[1].Frame.TimestampSeconds - preview.Rows[0].Frame.TimestampSeconds,
                Is.EqualTo(82_801d).Within(0.001));
        });
    }

    [Test]
    public void ParseFileReportsDlcDataLengthMismatch()
    {
        var path = WriteUtf8Csv(
            """
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,接收,13:01:27.906.0,0x241,标准帧,数据帧,0x02,48
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Encoding = CsvFileEncoding.Utf8 };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(result.Failures.Single().FieldName, Is.EqualTo("Data"));
        Assert.That(result.Failures.Single().Reason, Does.Contain("DLC"));
    }

    [Test]
    public void ParseFileSupportsCompactSingleColumnData()
    {
        var path = WriteUtf8Csv(
            """
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,接收,13:01:27.906.0,0x241,标准帧,数据帧,0x04,11223344
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Encoding = CsvFileEncoding.Utf8 };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(result.Rows.Single().Frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22, 0x33, 0x44 }));
    }

    [Test]
    public void ParseFileSupportsMultipleDataColumnsAndChannel()
    {
        var path = WriteUtf8Csv(
            """
            时间,ID,DLC,Data0,Data1,Data2,通道
            100,291,3,11,22,33,CAN2
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: null,
                DataColumns: new[] { 4, 5, 6 },
                Channel: 7),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Milliseconds,
            CanIdFormat = CsvCanIdFormat.Decimal,
            DataFormat = CsvDataFormat.MultipleColumnsHexBytes
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.SuccessCount, Is.EqualTo(1));
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(291));
            Assert.That(result.Rows[0].Frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22, 0x33 }));
            Assert.That(result.Rows[0].Channel, Is.EqualTo("CAN2"));
        });
    }

    [Test]
    public void ParseFileSupportsSegmentedIntervalsAndDec2HexFormulas()
    {
        var path = WriteGbkCsv(
            "index,time,Name,ID,Type,Format,Len,Data0,Data1,Data2,Data3,Data4,Data5,Data6,Data7\n" +
            "1,039.287.020,接收,=DEC2HEX(516),DATA,STANDARD,8,=DEC2HEX(0),=DEC2HEX(0),=DEC2HEX(2),=DEC2HEX(0),=DEC2HEX(0),=DEC2HEX(12),=DEC2HEX(0),=DEC2HEX(0)\n" +
            "2,000.005.246,接收,=DEC2HEX(265),DATA,STANDARD,8,=DEC2HEX(76),=DEC2HEX(72),=DEC2HEX(0),=DEC2HEX(0),=DEC2HEX(64),=DEC2HEX(69),=DEC2HEX(0),=DEC2HEX(0)");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "DEC2HEX 间隔时间",
            Columns = new CsvColumnMappings(
                Timestamp: 2,
                CanId: 4,
                Dlc: 7,
                Data: null,
                DataColumns: new[] { 8, 9, 10, 11, 12, 13, 14, 15 },
                Direction: 3,
                FrameFormat: 6,
                FrameKind: 5),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimestampPattern = "SSS.fff.uuu",
            TimestampValueMode = CsvTimestampValueMode.Interval,
            DataFormat = CsvDataFormat.MultipleColumnsHexBytes
        };

        var match = new CsvTemplateMatchValidator().Validate(path, template);
        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(match.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(result.SuccessCount, Is.EqualTo(2));
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(0x204));
            Assert.That(result.Rows[0].Frame.Data,
                Is.EqualTo(new byte[] { 0, 0, 2, 0, 0, 12, 0, 0 }));
            Assert.That(result.Rows[1].Frame.Id, Is.EqualTo(0x109));
            Assert.That(
                result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
                Is.EqualTo(0.005246).Within(0.000001));
        });
    }

    [Test]
    public void ParseFileUsesConfiguredTimeUnitAndDecimalId()
    {
        var path = WriteUtf8Csv(
            """
            时间,ID,DLC,Data
            1000,291,1,11
            1250,292,1,22
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Milliseconds,
            CanIdFormat = CsvCanIdFormat.Decimal
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.Rows[0].Frame.TimestampSeconds, Is.GreaterThan(1_500_000_000));
            Assert.That(
                result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
                Is.EqualTo(0.25).Within(0.000001));
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(291));
        });
    }

    [Test]
    public void ParseFileSupportsConfiguredDateTimePattern()
    {
        var path = WriteUtf8Csv(
            """
            时间,ID,DLC,Data
            2026/06/05 14:25:30.123,123,1,11
            2026/06/05 14:25:31.123,123,1,22
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.DateTimeText,
            TimestampPattern = "yyyy/MM/dd HH:mm:ss.fff"
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(
            result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
            Is.EqualTo(1).Within(0.000001));
    }

    [Test]
    public void ParseFileSupportsUnixMilliseconds()
    {
        var path = WriteUtf8Csv(
            """
            时间,ID,DLC,Data
            1749133530123,123,1,11
            1749133530623,123,1,22
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.UnixTimestamp,
            TimeUnit = CsvTimeUnit.Milliseconds
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(
            result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
            Is.EqualTo(0.5).Within(0.000001));
    }

    [Test]
    public void ParseFileSupportsConfiguredTimeOfDayWithCommaMilliseconds()
    {
        var path = WriteUtf8Csv(
            """
            时间,ID,DLC,Data
            "14:25:30,123",123,1,11
            "14:25:30,623",123,1,22
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.TimeOfDayText,
            TimestampPattern = @"hh\:mm\:ss\,fff"
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(
            result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
            Is.EqualTo(0.5).Within(0.000001));
    }

    [Test]
    public void ParseFileUsesConfiguredFrameTextAliasesIgnoringCaseAndWhitespace()
    {
        var path = WriteUtf8Csv(
            """
            Time,ID,Format,Kind,DLC,Data
            0,0x18FF00AA, X-FRAME , PAYLOAD ,1,11
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 5,
                Data: 6,
                FrameFormat: 3,
                FrameKind: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            FrameTextMappings = CsvFrameTextMappings.Default with
            {
                ExtendedFrameAliases = ["x-frame"],
                DataFrameAliases = ["payload"]
            }
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.Failures, Is.Empty);
            Assert.That(
                result.Rows.Single().Frame.Format,
                Is.EqualTo(CanFrameFormat.Extended));
        });
    }

    [Test]
    public void ConfiguredTimestampPatternDoesNotFallBackToFuzzyParsing()
    {
        var path = WriteUtf8Csv(
            """
            Time,ID,DLC,Data
            2026/07/03 10:20:30.123,123,1,11
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: 4),
            TimestampFormat = CsvTimestampFormat.DateTimeText,
            TimestampPattern = "yyyy-MM-dd HH:mm:ss.fff"
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(result.Failures.Single().FieldName, Is.EqualTo("时间戳"));
    }

    [Test]
    public void ParseFileReadsFirstHundredRowsFromGbkSample()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate();

        var result = new CsvPreviewParser().ParseFile(FindRepositoryFile("assets", "temp.csv"), template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.AttemptedRowCount, Is.EqualTo(100));
            Assert.That(result.SuccessCount, Is.EqualTo(100));
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(0x241));
            Assert.That(result.Rows[0].Frame.Dlc, Is.EqualTo(8));
            Assert.That(result.Rows[0].Frame.TimestampSeconds, Is.GreaterThan(1_500_000_000));
        });
    }

    [Test]
    public void BundledMillisecondMultiColumnTemplateParsesRepositorySampleWithoutFrameColumns()
    {
        var samplePath = FindRepositoryFile("assets", "csv-samples", "temp.csv");
        var templatePath = FindRepositoryFile(
            "assets",
            "time-ms-multicolumn.cantemplate");
        var template = new CsvTemplateSerializer().Load(templatePath);

        var match = new CsvTemplateMatchValidator().Validate(samplePath, template);
        var preview = new CsvPreviewParser().ParseFile(samplePath, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(match.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(template.TimeUnit, Is.EqualTo(CsvTimeUnit.Milliseconds));
            Assert.That(template.Columns.FrameFormat, Is.Null);
            Assert.That(template.Columns.FrameKind, Is.Null);
            Assert.That(preview.SuccessCount, Is.EqualTo(1));
            Assert.That(preview.FailureCount, Is.Zero);
            Assert.That(preview.Rows.Single().Frame.Id, Is.EqualTo(0x310));
            Assert.That(
                preview.Rows.Single().Frame.Format,
                Is.EqualTo(CanFrameFormat.Standard));
            Assert.That(
                preview.Rows.Single().Frame.Data,
                Is.EqualTo(new byte[] { 0x82, 0x3C, 0x81, 0xC4, 0x0E, 0x82, 0xBE, 0x04 }));
            Assert.That(preview.Rows.Single().Channel, Is.EqualTo("0"));
            Assert.That(preview.Rows.Single().Direction, Is.EqualTo("Rxd"));
        });
    }

    [Test]
    public void ParseFileRejectsTimestampUnitThatConflictsWithHeader()
    {
        var path = WriteUtf8Csv(
            """
            Time(ms),ID,DLC,Data
            36.1,123,1,11
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Seconds
        };

        var exception = Assert.Throws<CsvTimestampUnitMismatchException>(() =>
            new CsvPreviewParser().ParseFile(path, template, 100));

        Assert.Multiple(() =>
        {
            Assert.That(exception!.HeaderText, Is.EqualTo("Time(ms)"));
            Assert.That(exception.HeaderUnit, Is.EqualTo(CsvTimeUnit.Milliseconds));
            Assert.That(exception.TemplateUnit, Is.EqualTo(CsvTimeUnit.Seconds));
        });
    }

    [Test]
    public void ParseFileSupportsUsbCanNumericTimestampAndSpacedHexSuffix()
    {
        var path = WriteGbkCsv(
            """
            序号,传输方向,时间标识,ID(HEX),帧格式,帧类型,数据长度,数据(HEX)
            0,接收,7159.7841,00000330 H,标准帧,数据帧,8,05 0A 00 00 04 D6 00 00
            1,接收,7159.9841,00000332 H,标准帧,数据帧,8,00 00 B1 00 00 00 00 00
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Seconds
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(result.SuccessCount, Is.EqualTo(2));
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(0x330));
            Assert.That(
                result.Rows[1].Frame.TimestampSeconds - result.Rows[0].Frame.TimestampSeconds,
                Is.EqualTo(0.2).Within(0.000001));
            Assert.That(
                result.Rows[0].Frame.Data,
                Is.EqualTo(new byte[] { 0x05, 0x0A, 0x00, 0x00, 0x04, 0xD6, 0x00, 0x00 }));
        });
    }

    [Test]
    public void ParseFileCanReverseSingleColumnDataByTemplate()
    {
        var path = WriteUtf8Csv(
            """
            Time,ID,DLC,Data
            1.5,330H,4,01 02 A0 FF
            """);
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            DataByteOrder = CsvDataByteOrder.ReverseWholeFrame
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(
                result.Rows.Single().Frame.Data,
                Is.EqualTo(new byte[] { 0xFF, 0xA0, 0x02, 0x01 }));
        });
    }

    [Test]
    public void ParseFileReadsFirstHundredRowsFromTemp2GbkSample()
    {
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

        var result = new CsvPreviewParser().ParseFile(
            FindRepositoryFile("assets", "temp2.csv"),
            template,
            100);

        Assert.Multiple(() =>
        {
            Assert.That(result.AttemptedRowCount, Is.EqualTo(100));
            Assert.That(result.SuccessCount, Is.EqualTo(100));
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(result.Rows[0].Frame.Id, Is.EqualTo(0x1801FFF4));
            Assert.That(
                result.Rows[0].Frame.Data,
                Is.EqualTo(new byte[] { 0x11, 0x60, 0xA1, 0xAF, 0x16, 0x63, 0xF1, 0x7C }));
        });
    }

    [Test]
    public void ParseFileDoesNotSkipFirstDataRowWhenThereIsNoHeader()
    {
        var path = WriteUtf8Csv("1,接收,13:01:27.906.0,0x241,标准帧,数据帧,0x01,48");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            HeaderRowCount = 0
        };

        var result = new CsvPreviewParser().ParseFile(path, template, 100);

        Assert.That(result.SuccessCount, Is.EqualTo(1));
    }

    private static string WriteUtf8Csv(string contents)
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, contents, new UTF8Encoding(false));
        return path;
    }

    private static string WriteGbkCsv(string contents)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, contents, Encoding.GetEncoding(54936));
        return path;
    }

    private static string FindRepositoryFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"无法从测试目录定位仓库文件：{Path.Combine(relativeParts)}");
    }
}
