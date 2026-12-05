using System.Text;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class LogTailReaderTests
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task UnicodeLinesSurviveEveryByteBoundary(bool bigEndian, bool utf32)
    {
        Encoding encoding = utf32 ? new UTF32Encoding(bigEndian, true, true) : new UnicodeEncoding(bigEndian, true, true);
        var bytes = Combine(encoding.GetPreamble(), encoding.GetBytes("电压\r\n值\n"));
        var path = WriteTempBytes([]);
        try
        {
            var reader = new LogTailReader(path, encoding);
            var lines = new List<string>();
            foreach (var value in bytes)
            {
                await AppendBytesAsync(path, [value]);
                lines.AddRange((await reader.ReadNewLinesAsync()).Lines);
            }
            Assert.That(lines, Is.EqualTo(new[] { "电压", "值" }));
            Assert.That(reader.PendingBytes, Is.Empty);
            Assert.That(reader.Position, Is.EqualTo(bytes.Length));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task LargeInputIsReadInBoundedBatchesWithoutLosingLines()
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("1234567\n", 50000)));
        var path = WriteTempBytes(bytes);
        try
        {
            var reader = new LogTailReader(path, new UTF8Encoding(false, true));
            var lines = new List<string>();
            while (reader.Position < bytes.Length)
            {
                var previous = reader.Position;
                lines.AddRange((await reader.ReadNewLinesAsync()).Lines);
                Assert.That(reader.Position - previous, Is.InRange(1, LogTailReader.MaximumBatchBytes));
            }
            Assert.That(lines, Has.Count.EqualTo(50000));
            Assert.That(lines.All(line => line == "1234567"), Is.True);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task DecodeFailureDoesNotAdvancePosition()
    {
        var path = WriteTempBytes([0xff, 10]);
        try
        {
            var reader = new LogTailReader(path, new UTF8Encoding(false, true));
            Assert.ThrowsAsync<DecoderFallbackException>(async () => await reader.ReadNewLinesAsync());
            Assert.That(reader.Position, Is.Zero);
            await File.WriteAllBytesAsync(path, [65, 10]);
            Assert.That((await reader.ReadNewLinesAsync()).Lines, Is.EqualTo(new[] { "A" }));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task Reads_only_appended_complete_lines()
    {
        var path = WriteTempFile("first\n");
        try
        {
            var reader = new LogTailReader(path, Encoding.UTF8);

            var initial = await reader.ReadNewLinesAsync();
            await File.AppendAllTextAsync(path, "second\nthird\n", Encoding.UTF8);
            var appended = await reader.ReadNewLinesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(initial.Lines, Is.EqualTo(new[] { "first" }));
                Assert.That(appended.Lines, Is.EqualTo(new[] { "second", "third" }));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Buffers_incomplete_trailing_line_until_next_append()
    {
        var path = WriteTempFile("first\npartial");
        try
        {
            var reader = new LogTailReader(path, Encoding.UTF8);

            var firstRead = await reader.ReadNewLinesAsync();
            await File.AppendAllTextAsync(path, " line\nnext\n", Encoding.UTF8);
            var secondRead = await reader.ReadNewLinesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(firstRead.Lines, Is.EqualTo(new[] { "first" }));
                Assert.That(secondRead.Lines, Is.EqualTo(new[] { "partial line", "next" }));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Continues_buffered_partial_line_from_existing_position()
    {
        var path = WriteTempFile("first\npartial");
        try
        {
            var reader = new LogTailReader(
                path,
                Encoding.UTF8,
                new FileInfo(path).Length,
                "partial");
            await File.AppendAllTextAsync(path, " line\nnext\n", Encoding.UTF8);

            var result = await reader.ReadNewLinesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(result.Lines, Is.EqualTo(new[] { "partial line", "next" }));
                Assert.That(reader.PendingText, Is.Empty);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Buffers_split_utf8_multibyte_character_until_next_append()
    {
        var encoding = Encoding.UTF8;
        var lineBytes = encoding.GetBytes("方向=接收\n");
        var splitIndex = encoding.GetBytes("方").Length - 1;
        var path = WriteTempBytes(Combine(
            encoding.GetBytes("first\n"),
            lineBytes[..splitIndex]));
        try
        {
            var reader = new LogTailReader(path, encoding);

            var firstRead = await reader.ReadNewLinesAsync();
            await AppendBytesAsync(path, lineBytes[splitIndex..]);
            var secondRead = await reader.ReadNewLinesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(firstRead.Lines, Is.EqualTo(new[] { "first" }));
                Assert.That(secondRead.Lines, Is.EqualTo(new[] { "方向=接收" }));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Buffers_split_gbk_multibyte_character_until_next_append()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding("GBK");
        var lineBytes = encoding.GetBytes("方向=接收\n");
        var splitIndex = encoding.GetBytes("方").Length - 1;
        var path = WriteTempBytes(Combine(
            encoding.GetBytes("first\n"),
            lineBytes[..splitIndex]));
        try
        {
            var reader = new LogTailReader(path, encoding);

            var firstRead = await reader.ReadNewLinesAsync();
            await AppendBytesAsync(path, lineBytes[splitIndex..]);
            var secondRead = await reader.ReadNewLinesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(firstRead.Lines, Is.EqualTo(new[] { "first" }));
                Assert.That(secondRead.Lines, Is.EqualTo(new[] { "方向=接收" }));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Detects_file_truncation()
    {
        var path = WriteTempFile("first\nsecond\n");
        try
        {
            var reader = new LogTailReader(path, Encoding.UTF8);
            await reader.ReadNewLinesAsync();
            await File.WriteAllTextAsync(path, "new\n", Encoding.UTF8);

            var result = await reader.ReadNewLinesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(result.IsTruncated, Is.True);
                Assert.That(result.Message, Does.Contain("覆盖"));
                Assert.That(result.Lines, Is.Empty);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Uses_shared_read_write_file_access()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.asc");
        try
        {
            await using (var writer = new FileStream(
                             path,
                             FileMode.Create,
                             FileAccess.ReadWrite,
                             FileShare.ReadWrite))
            {
                var bytes = Encoding.UTF8.GetBytes("first\n");
                await writer.WriteAsync(bytes);
                await writer.FlushAsync();
                var reader = new LogTailReader(path, Encoding.UTF8);

                var result = await reader.ReadNewLinesAsync();

                Assert.That(result.Lines, Is.EqualTo(new[] { "first" }));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.asc");
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    private static string WriteTempBytes(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.asc");
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] Combine(params byte[][] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return result;
    }

    private static async Task AppendBytesAsync(string path, byte[] bytes)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite);
        await stream.WriteAsync(bytes);
    }
}
