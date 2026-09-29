using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class CsvLogFrameParserTests
{
    [Test]
    public void FormalParserRejectsTimestampUnitThatConflictsWithHeader()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(
            path,
            "Time(ms),ID,DLC,Data" + Environment.NewLine +
            "36.1,123,1,11",
            new UTF8Encoding(false));
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = new CsvColumnMappings(1, 2, 3, 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Seconds
        };

        try
        {
            Assert.ThrowsAsync<CsvTimestampUnitMismatchException>(async () =>
                await new CsvLogFrameParser().ParseAsync(
                    new LogParseRequest(path, template),
                    (_, _) => ValueTask.CompletedTask));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task FormalParserMatchesPreviewAndCountsInvalidAndRemoteRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8
        };
        File.WriteAllText(
            path,
            """
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,接收,13:01:27.906.0,0x00000241,标准帧,数据帧,0x02,11 22
            2,接收,13:01:28.006.0,0x00000242,标准帧,数据帧,0x02,33 44
            3,接收,13:01:28.106.0,0x00000243,标准帧,数据帧,0x02,55
            4,接收,13:01:28.206.0,0x00000244,标准帧,远程帧,0x08,
            """,
            new UTF8Encoding(false));

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });
            var preview = new CsvPreviewParser().ParseFile(path, template, 100);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Completed));
                Assert.That(summary.TotalLines, Is.EqualTo(5));
                Assert.That(summary.DataFrames, Is.EqualTo(2));
                Assert.That(summary.ErrorLines, Is.EqualTo(1));
                Assert.That(summary.IgnoredLines, Is.EqualTo(1));
                Assert.That(summary.RemoteFrames, Is.EqualTo(1));
                Assert.That(frames.Select(frame => frame.TimestampSeconds),
                    Is.EqualTo(preview.Rows.Take(2).Select(row => row.Frame.TimestampSeconds)));
                Assert.That(frames.Select(frame => frame.Id),
                    Is.EqualTo(preview.Rows.Take(2).Select(row => row.Frame.Id)));
                Assert.That(frames.Select(frame => frame.Format),
                    Is.EqualTo(preview.Rows.Take(2).Select(row => row.Frame.Format)));
                Assert.That(frames.Select(frame => frame.Data.ToArray()),
                    Is.EqualTo(preview.Rows.Take(2).Select(row => row.Frame.Data.ToArray())));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task FormalParserMatchesPreviewWhenSingleColumnDataIsReversed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Seconds,
            DataByteOrder = CsvDataByteOrder.ReverseWholeFrame
        };
        File.WriteAllText(
            path,
            "序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据\n" +
            "1,接收,7159.7841,00000330 H,标准帧,数据帧,4,01 02 A0 FF\n",
            new UTF8Encoding(false));

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });
            var preview = new CsvPreviewParser().ParseFile(path, template, 100);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Completed));
                Assert.That(summary.DataFrames, Is.EqualTo(1));
                Assert.That(summary.ErrorLines, Is.EqualTo(0));
                Assert.That(frames, Has.Count.EqualTo(1));
                Assert.That(frames[0].Id, Is.EqualTo(0x330));
                Assert.That(frames[0].Data.ToArray(), Is.EqualTo(new byte[] { 0xFF, 0xA0, 0x02, 0x01 }));
                Assert.That(frames[0].Data.ToArray(), Is.EqualTo(preview.Rows[0].Frame.Data.ToArray()));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task FormalParserAccumulatesSegmentedRelativeIntervals()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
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
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(
            path,
            "index,time,Name,ID,Type,Format,Len,Data0,Data1,Data2,Data3,Data4,Data5,Data6,Data7\n" +
            "1,039.287.020,接收,=DEC2HEX(516),DATA,STANDARD,8,=DEC2HEX(0),=DEC2HEX(0),=DEC2HEX(2),=DEC2HEX(0),=DEC2HEX(0),=DEC2HEX(12),=DEC2HEX(0),=DEC2HEX(0)\n" +
            "2,000.005.246,接收,=DEC2HEX(265),DATA,STANDARD,8,=DEC2HEX(76),=DEC2HEX(72),=DEC2HEX(0),=DEC2HEX(0),=DEC2HEX(64),=DEC2HEX(69),=DEC2HEX(0),=DEC2HEX(0)",
            Encoding.GetEncoding(936));

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });
            var preview = new CsvPreviewParser().ParseFile(path, template, 100);

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(2));
                Assert.That(summary.ErrorLines, Is.Zero);
                Assert.That(frames, Has.Count.EqualTo(2));
                Assert.That(
                    frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                    Is.EqualTo(0.005246).Within(0.000001));
                Assert.That(frames.Select(frame => frame.TimestampSeconds),
                    Is.EqualTo(preview.Rows.Select(row => row.Frame.TimestampSeconds)));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void RequiresCsvTemplate()
    {
        var request = new LogParseRequest("sample.csv");

        var exception = Assert.ThrowsAsync<ArgumentException>(async () =>
            await new CsvLogFrameParser().ParseAsync(request, (_, _) => ValueTask.CompletedTask));

        Assert.That(exception!.Message, Does.Contain("CSV 模板"));
    }

    [Test]
    public void DoesNotSwallowConsumerFormatException()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8
        };
        File.WriteAllText(
            path,
            """
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,接收,13:01:27.906.0,0x00000241,标准帧,数据帧,0x01,11
            """,
            new UTF8Encoding(false));

        try
        {
            var exception = Assert.ThrowsAsync<FormatException>(async () =>
                await new CsvLogFrameParser().ParseAsync(
                    new LogParseRequest(path, template),
                    (_, _) => throw new FormatException("consumer failed")));

            Assert.That(exception!.Message, Is.EqualTo("consumer failed"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ProgressUsesUnderlyingStreamPositionForCrLfFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8
        };
        var rows = Enumerable.Range(0, 10_000)
            .Select(index =>
                $"{index},接收,13:01:27.906.0,0x00000241,标准帧,数据帧,0x08,00 01 02 03 04 05 06 07");
        File.WriteAllText(
            path,
            "序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据\r\n" +
            string.Join("\r\n", rows) +
            "\r\n",
            new UTF8Encoding(false));
        var progress = new RecordingProgress();
        using var cancellation = new CancellationTokenSource();

        try
        {
            await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (_, _) =>
                {
                    cancellation.Cancel();
                    return ValueTask.CompletedTask;
                },
                progress,
                cancellation.Token);

            var positiveProgress = progress.Values.First(value => value.ProcessedBytes > 0);
            Assert.That(positiveProgress.ProcessedBytes, Is.GreaterThan(1024));
            Assert.That(positiveProgress.ProcessedBytes, Is.LessThan(new FileInfo(path).Length));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase(CsvTimestampFormat.RelativeNumber, "NaN")]
    [TestCase(CsvTimestampFormat.RelativeNumber, "Infinity")]
    [TestCase(CsvTimestampFormat.UnixTimestamp, "-Infinity")]
    public async Task RejectsNonFiniteNumericTimestamp(
        CsvTimestampFormat timestampFormat,
        string timestamp)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            TimestampFormat = timestampFormat,
            TimeUnit = CsvTimeUnit.Seconds
        };
        File.WriteAllText(
            path,
            $"""
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,接收,{timestamp},0x00000241,标准帧,数据帧,0x01,11
            """,
            new UTF8Encoding(false));
        var consumed = 0;

        try
        {
            var summary = await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (_, _) =>
                {
                    consumed++;
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(0));
                Assert.That(summary.ErrorLines, Is.EqualTo(1));
                Assert.That(consumed, Is.EqualTo(0));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ReportsOneHundredPercentAfterSuccessfulParse()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8
        };
        File.WriteAllText(
            path,
            """
            序号,传输方向,时间戳,ID,帧格式,帧类型,长度,数据
            1,接收,13:01:27.906.0,0x00000241,标准帧,数据帧,0x01,11
            """,
            new UTF8Encoding(false));
        var progress = new RecordingProgress();

        try
        {
            await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (_, _) => ValueTask.CompletedTask,
                progress);

            Assert.Multiple(() =>
            {
                Assert.That(progress.Values.Select(value => value.Percent), Is.Ordered);
                Assert.That(progress.Values[^1].Percent, Is.EqualTo(100));
                Assert.That(progress.Values[^1].ProcessedBytes, Is.EqualTo(progress.Values[^1].TotalBytes));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task CountsFrameFormatInferenceWhenTemplateHasNoFormatColumn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = CsvTemplate.CreateCurrentSampleTemplate().Columns with
            {
                FrameFormat = null
            }
        };
        File.WriteAllText(
            path,
            """
            序号,传输方向,时间戳,ID,未使用,帧类型,长度,数据
            1,接收,13:01:27.906.0,0x00000241,,数据帧,0x01,11
            """,
            new UTF8Encoding(false));

        try
        {
            var summary = await new CsvLogFrameParser().ParseAsync(
                new LogParseRequest(path, template),
                (_, _) => ValueTask.CompletedTask);

            Assert.That(summary.InferredFrameFormats, Is.EqualTo(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ParsesRepositoryCsvSampleWithSavedTemplate()
    {
        var csvPath = FindRepositoryFile("assets", "temp.csv");
        var templatePath = FindRepositoryFile("assets", "temp.cantemplate");
        var template = new CsvTemplateSerializer().Load(templatePath);
        long consumed = 0;

        var summary = await new CsvLogFrameParser().ParseAsync(
            new LogParseRequest(csvPath, template),
            (_, _) =>
            {
                consumed++;
                return ValueTask.CompletedTask;
            });

        Assert.Multiple(() =>
        {
            Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Completed));
            Assert.That(summary.DataFrames, Is.GreaterThan(10_000));
            Assert.That(summary.DataFrames, Is.EqualTo(consumed));
            Assert.That(summary.ErrorLines, Is.EqualTo(0));
        });
    }

    private sealed class RecordingProgress : IProgress<LogParseProgress>
    {
        public List<LogParseProgress> Values { get; } = new();

        public void Report(LogParseProgress value) => Values.Add(value);
    }

    private static string FindRepositoryFile(params string[] relativeSegments)
    {
        var current = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(new[] { current.FullName }.Concat(relativeSegments).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException($"找不到仓库文件：{Path.Combine(relativeSegments)}");
    }
}
