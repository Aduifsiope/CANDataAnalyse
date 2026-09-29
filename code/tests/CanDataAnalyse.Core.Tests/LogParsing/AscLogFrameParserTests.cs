using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;
using System.Diagnostics;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class AscLogFrameParserTests
{
    [Test]
    public async Task RepairsRecognizableHundredSecondCarryAnd32BitCounterWrap()
    {
        var path = WriteTempFile(
            """
            date Thu Sep 24 09:11:05 AM 2026
            base hex timestamps absolute
            93299.704900 1 339 Rx d 1 01
            93200.000800 1 339 Rx d 1 02
            93300.100700 1 339 Rx d 1 03
            429496.650700 1 339 Rx d 1 04
            0.021000 1 339 Rx d 1 05
            14.846000 1 339 Rx d 1 06
            """);

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });
            var selected = new SelectedSignal(
                0x339,
                CanFrameFormat.Standard,
                "BMS2_InfoPack",
                "bms2_statusPackCurrentAvg",
                "A",
                "#1f77b4",
                true);
            var source = new ChartSeriesSource(new SignalTimeSeries(
                selected,
                frames.Select(frame => frame.TimestampSeconds),
                frames.Select(frame => (double)frame.Data[0])));
            var display = new ChartDisplayDataBuilder().Build(
                new[] { source },
                new ChartViewport(
                    frames[0].TimestampSeconds,
                    frames[^1].TimestampSeconds,
                    1000));

            Assert.Multiple(() =>
            {
                Assert.That(frames.Select(frame => frame.TimestampSeconds), Is.Ordered);
                Assert.That(frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                    Is.EqualTo(0.2959).Within(0.00001));
                Assert.That(frames[4].TimestampSeconds - frames[3].TimestampSeconds,
                    Is.EqualTo(0.0999).Within(0.00001));
                Assert.That(frames[5].TimestampSeconds - frames[4].TimestampSeconds,
                    Is.EqualTo(14.825).Within(0.00001));
                Assert.That(summary.CorrectedTimestampAnomalies, Is.EqualTo(2));
                Assert.That(source.ValidationDiagnostic, Is.Null);
                Assert.That(display.Series, Has.Count.EqualTo(1));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task DoesNotCorrectUnexplainedAbsoluteTimeRegression()
    {
        var path = WriteTempFile(
            """
            base hex timestamps absolute
            150.000000 1 339 Rx d 1 01
            140.000000 1 339 Rx d 1 02
            160.000000 1 339 Rx d 1 03
            """);

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                    Is.EqualTo(-10).Within(0.00001));
                Assert.That(summary.TimestampRegressions, Is.EqualTo(1));
                Assert.That(summary.CorrectedTimestampAnomalies, Is.Zero);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task UsesCorrectedCounterTailWhenAscHasNoDateHeader()
    {
        var path = WriteTempFile(
            """
            base hex timestamps absolute
            429496.650700 1 339 Rx d 1 01
            0.021000 1 339 Rx d 1 02
            14.846000 1 339 Rx d 1 03
            """);

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });

            var fileEnd = LogTimestampResolver.ToUnixSeconds(
                new DateTimeOffset(File.GetLastWriteTime(path)));
            Assert.Multiple(() =>
            {
                Assert.That(frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                    Is.EqualTo(0.0999).Within(0.00001));
                Assert.That(frames[^1].TimestampSeconds,
                    Is.EqualTo(fileEnd).Within(1));
                Assert.That(summary.CorrectedTimestampAnomalies, Is.EqualTo(1));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ParsesClassicAndCanFdFramesAndClassifiesOtherLines()
    {
        var path = WriteTempFile(
            """
            date Mon Aug 18 05:37:40 PM 2025
            base hex timestamps absolute

            0.100000 1 123 Rx d 2 11 22
            0.200000 1 18FF50E5x Tx d 1 AA
            0.300000 1 123 Rx r 8
            0.400000 1 ErrorFrame
            0.500000 1 123 Rx d 2 11
            0.600000 CANFD 1 Rx 123 0 0 8 8 00 00 00 00 00 00 00 00
            """);

        try
        {
            var frames = new List<CanFrame>();
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Completed));
                Assert.That(summary.TotalLines, Is.EqualTo(9));
                Assert.That(summary.DataFrames, Is.EqualTo(3));
                Assert.That(summary.ErrorLines, Is.EqualTo(1));
                Assert.That(summary.IgnoredLines, Is.EqualTo(3));
                Assert.That(summary.RemoteFrames, Is.EqualTo(1));
                Assert.That(summary.ErrorFrames, Is.EqualTo(1));
                Assert.That(summary.ClassicDataFrames, Is.EqualTo(2));
                Assert.That(summary.CanFdDataFrames, Is.EqualTo(1));
                Assert.That(frames, Has.Count.EqualTo(3));
                var expectedStart = LogTimestampResolver.ToUnixSeconds(
                    LogTimestampResolver.ToLocalOffset(
                        new DateTime(2025, 8, 18, 17, 37, 40, 100)));
                Assert.That(frames[0].TimestampSeconds, Is.EqualTo(expectedStart).Within(0.001));
                Assert.That(frames[0].Id, Is.EqualTo(0x123));
                Assert.That(frames[0].Format, Is.EqualTo(CanFrameFormat.Standard));
                Assert.That(frames[0].Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
                Assert.That(
                    frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                    Is.EqualTo(0.1).Within(0.000001));
                Assert.That(frames[1].Id, Is.EqualTo(0x18FF50E5));
                Assert.That(frames[1].Format, Is.EqualTo(CanFrameFormat.Extended));
                Assert.That(frames[2].Protocol, Is.EqualTo(CanProtocolType.CanFd));
                Assert.That(frames[2].DlcCode, Is.EqualTo(8));
                Assert.That(frames[2].DataLength, Is.EqualTo(8));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ParsesClassicDataFrameWithVectorMetadataTail()
    {
        var path = WriteTempFile(
            "0.003040 1 123 Tx d 2 00 01 Length = 768000 BitCount = 67 ID = 291");
        var frames = new List<CanFrame>();

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(1));
                Assert.That(summary.ErrorLines, Is.EqualTo(0));
                Assert.That(frames, Has.Count.EqualTo(1));
                Assert.That(frames[0].Id, Is.EqualTo(0x123));
                Assert.That(frames[0].Data, Is.EqualTo(new byte[] { 0x00, 0x01 }));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ParsesRemoteFrameVariantsWithOptionalDlcAndMetadataTail()
    {
        var path = WriteTempFile(
            """
            2.510001 2 100 Rx r
            2.520002 3 200 Tx r Length = 1704000 BitCount = 145 ID = 88888888x
            2.584921 4 300 Rx r 8 Length = 1704000 BitCount = 145 ID = 88888888x
            """);

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) => ValueTask.CompletedTask);

            Assert.Multiple(() =>
            {
                Assert.That(summary.RemoteFrames, Is.EqualTo(3));
                Assert.That(summary.ErrorLines, Is.EqualTo(0));
                Assert.That(summary.DataFrames, Is.EqualTo(0));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task UsesDecimalBaseForCanIdAndDataBytes()
    {
        var path = WriteTempFile(
            """
            base dec timestamps absolute
            0.1000 1 291 Rx d 4 17 34 51 68
            0.1250 1 1752286x Tx d 2 170 85
            """);
        var frames = new List<CanFrame>();

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(2));
                Assert.That(summary.ErrorLines, Is.EqualTo(0));
                Assert.That(frames[0].Id, Is.EqualTo(0x123));
                Assert.That(frames[0].Data, Is.EqualTo(new byte[] { 0x11, 0x22, 0x33, 0x44 }));
                Assert.That(frames[1].Id, Is.EqualTo(0x1ABCDE));
                Assert.That(frames[1].Format, Is.EqualTo(CanFrameFormat.Extended));
                Assert.That(frames[1].Data, Is.EqualTo(new byte[] { 0xAA, 0x55 }));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task AccumulatesRelativeTimestampsAcrossAllTimedEvents()
    {
        var path = WriteTempFile(
            """
            date Fri Aug 14 23:05:06.000 2026
            base hex timestamps relative
            0.100 1 123 Rx d 1 11
            0.025 TriggerEvent: SyntheticCondition
            0.010 1 124 Rx d 1 22
            """);
        var frames = new List<CanFrame>();

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (frame, _) =>
                {
                    frames.Add(frame);
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(2));
                Assert.That(summary.ErrorLines, Is.EqualTo(0));
                Assert.That(summary.IgnoredLines, Is.EqualTo(3));
                Assert.That(
                    frames[1].TimestampSeconds - frames[0].TimestampSeconds,
                    Is.EqualTo(0.035).Within(0.000001));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ReportsProgressAndSupportsCancellation()
    {
        var path = WriteTempFile(string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 10_000).Select(index => $"{index / 10d:F6} 1 123 Rx d 8 00 01 02 03 04 05 06 07")));
        var progress = new RecordingProgress();
        using var cancellation = new CancellationTokenSource();
        var consumed = 0;

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) =>
                {
                    consumed++;
                    if (consumed == 1)
                    {
                        cancellation.Cancel();
                    }

                    return ValueTask.CompletedTask;
                },
                progress,
                cancellation.Token);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Canceled));
                Assert.That(consumed, Is.EqualTo(1));
                Assert.That(progress.Values, Is.Not.Empty);
                Assert.That(progress.Values.Select(value => value.Percent), Is.Ordered);
                Assert.That(progress.Values[^1].Percent, Is.LessThan(100));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void DoesNotSwallowConsumerFormatException()
    {
        var path = WriteTempFile("0.100000 1 123 Rx d 1 11");
        try
        {
            var exception = Assert.ThrowsAsync<FormatException>(async () =>
                await new AscLogFrameParser().ParseAsync(
                    new LogParseRequest(path),
                    (_, _) => throw new FormatException("consumer failed")));

            Assert.That(exception!.Message, Is.EqualTo("consumer failed"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task CountsMalformedRemoteFrameAndFrameLikeInvalidTimestampAsErrors()
    {
        var path = WriteTempFile(
            """
            0.100000 1 123 Rx r BAD
            BAD 1 123 Rx d 1 11
            ordinary header text
            """);

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) => ValueTask.CompletedTask);

            Assert.Multiple(() =>
            {
                Assert.That(summary.RemoteFrames, Is.EqualTo(0));
                Assert.That(summary.ErrorLines, Is.EqualTo(2));
                Assert.That(summary.IgnoredLines, Is.EqualTo(1));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task RejectsInvalidChannelAndDirection()
    {
        var path = WriteTempFile(
            """
            0.100000 BAD 123 Rx d 1 11
            0.200000 1 124 SIDEWAYS d 1 22
            """);
        var consumed = 0;

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) =>
                {
                    consumed++;
                    return ValueTask.CompletedTask;
                });

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(0));
                Assert.That(summary.ErrorLines, Is.EqualTo(2));
                Assert.That(consumed, Is.EqualTo(0));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task CountsTruncatedFramePrefixAsError()
    {
        var path = WriteTempFile("0.300000 1 125 Rx");

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) => ValueTask.CompletedTask);

            Assert.Multiple(() =>
            {
                Assert.That(summary.ErrorLines, Is.EqualTo(1));
                Assert.That(summary.IgnoredLines, Is.EqualTo(0));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("-Infinity")]
    public async Task RejectsNonFiniteTimestamp(string timestamp)
    {
        var path = WriteTempFile($"{timestamp} 1 123 Rx d 1 11");
        var consumed = 0;

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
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
    public async Task FindsErrorFrameTokenBeyondNormalFrameFieldCount()
    {
        var path = WriteTempFile(
            string.Join(' ', Enumerable.Repeat("field", 20)) + " ErrorFrame");

        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) => ValueTask.CompletedTask);

            Assert.Multiple(() =>
            {
                Assert.That(summary.ErrorFrames, Is.EqualTo(1));
                Assert.That(summary.ErrorLines, Is.EqualTo(0));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    [NonParallelizable]
    public async Task TypicalFramesAllocateLessThanEightHundredBytesPerFrame()
    {
        const int frameCount = 20_000;
        var path = WriteTempFile(string.Join(
            Environment.NewLine,
            Enumerable.Range(0, frameCount).Select(index =>
                $"{index}.000000 1 123 Rx d 8 00 01 02 03 04 05 06 07")));

        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var before = GC.GetTotalAllocatedBytes(precise: true);

            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) => ValueTask.CompletedTask);

            var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - before;
            var bytesPerFrame = allocatedBytes / (double)frameCount;
            TestContext.Progress.WriteLine(
                $"ASC managed allocations: {allocatedBytes:N0} bytes, " +
                $"{bytesPerFrame:N1} bytes/frame.");

            Assert.Multiple(() =>
            {
                Assert.That(summary.DataFrames, Is.EqualTo(frameCount));
                Assert.That(bytesPerFrame, Is.LessThan(800));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ProgressUsesUnderlyingStreamPositionForCrLfFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.asc");
        var lines = Enumerable.Range(0, 10_000)
            .Select(index => $"{index}.000000 1 123 Rx d 8 00 01 02 03 04 05 06 07");
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n");
        var progress = new RecordingProgress();
        using var cancellation = new CancellationTokenSource();

        try
        {
            await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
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

    [Test]
    public async Task MarksLogDisorderedAtTenRegressionsAndOnePercent()
    {
        var lines = new List<string>();
        for (var index = 0; index < 1000; index++)
        {
            var timestamp = index;
            if (index is >= 100 and <= 109)
            {
                timestamp = -index;
            }

            lines.Add($"{timestamp}.000000 1 123 Rx d 1 00");
        }

        var path = WriteTempFile(string.Join(Environment.NewLine, lines));
        try
        {
            var summary = await new AscLogFrameParser().ParseAsync(
                new LogParseRequest(path),
                (_, _) => ValueTask.CompletedTask);

            Assert.Multiple(() =>
            {
                Assert.That(summary.TimestampRegressions, Is.EqualTo(10));
                Assert.That(summary.IsPossiblyOutOfOrder, Is.True);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    [Explicit("约 205 MiB 的仓库性能验收样本。")]
    public async Task ParsesRepositoryAscPerformanceSample()
    {
        var path = FindRepositoryFile("assets", "temp.asc");
        long consumed = 0;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();

        var summary = await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (_, _) =>
            {
                consumed++;
                return ValueTask.CompletedTask;
            });
        stopwatch.Stop();
        var allocatedBytes =
            GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        TestContext.Progress.WriteLine(
            $"ASC: {new FileInfo(path).Length:N0} bytes, {summary.TotalLines:N0} lines, " +
            $"{summary.DataFrames:N0} frames, {summary.ErrorLines:N0} errors, " +
            $"{stopwatch.Elapsed.TotalSeconds:F2} s, " +
            $"{allocatedBytes / 1024d / 1024d:N1} MiB allocated, " +
            $"{allocatedBytes / (double)Math.Max(1, summary.DataFrames):N1} bytes/frame");

        Assert.Multiple(() =>
        {
            Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Completed));
            Assert.That(summary.DataFrames, Is.GreaterThan(1_000_000));
            Assert.That(summary.DataFrames, Is.EqualTo(consumed));
            Assert.That(summary.ErrorLines, Is.EqualTo(0));
        });
    }

    private static string WriteTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.asc");
        File.WriteAllText(path, content);
        return path;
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
