using System.Collections.Concurrent;
using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvEncodingDetector
{
    private const int SampleSize = 256 * 1024;
    private static readonly ConcurrentDictionary<FileSignature, CsvEncodingDetectionResult> Cache = new();

    static CsvEncodingDetector() =>
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public CsvEncodingDetectionResult Detect(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var info = new FileInfo(filePath);
        var signature = new FileSignature(
            Path.GetFullPath(filePath),
            info.Length,
            info.LastWriteTimeUtc);
        foreach (var stale in Cache.Keys.Where(key =>
                     key.Path.Equals(signature.Path, StringComparison.OrdinalIgnoreCase) &&
                     key != signature))
        {
            Cache.TryRemove(stale, out _);
        }

        return Cache.GetOrAdd(signature, static key => DetectCore(key));
    }

    public bool TryGetCached(
        string filePath,
        out CsvEncodingDetectionResult? result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            result = null;
            return false;
        }

        var signature = new FileSignature(
            Path.GetFullPath(filePath),
            info.Length,
            info.LastWriteTimeUtc);
        return Cache.TryGetValue(signature, out result);
    }

    public CsvEncodingDetectionResult Detect(
        string filePath,
        IEnumerable<CsvTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var initial = Detect(filePath);
        var candidates = new[] { initial.DisplayName }
            .Concat(initial.AmbiguousCandidates)
            .Distinct(StringComparer.Ordinal)
            .Select(name => (Name: name, Encoding: ResolveDisplayEncoding(name)))
            .Where(candidate => candidate.Encoding is not null)
            .Select(candidate => (candidate.Name, Encoding: candidate.Encoding!))
            .ToArray();
        if (candidates.Length <= 1 ||
            initial.Reason == "BOM" ||
            initial.Reason == "Content is valid strict UTF-8.")
        {
            return initial;
        }

        var templateArray = templates.ToArray();
        if (templateArray.Length == 0)
        {
            return initial;
        }

        var sample = ReadSample(filePath, new FileInfo(filePath).Length);
        var ranked = candidates
            .Select(candidate => new
            {
                candidate.Name,
                candidate.Encoding,
                Score = ScoreTemplates(sample, candidate.Encoding, templateArray)
            })
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Name == initial.DisplayName ? 0 : 1)
            .ToArray();
        if (ranked[0].Score <= 0)
        {
            return initial;
        }

        var selected = ranked[0];
        var refined = initial with
        {
            Encoding = selected.Encoding,
            DisplayName = selected.Name,
            Reason = "Selected by CSV structure and template sample parsing.",
            AmbiguousCandidates = ranked
                .Skip(1)
                .Where(candidate => Math.Abs(selected.Score - candidate.Score) < 0.0001)
                .Select(candidate => candidate.Name)
                .ToArray()
        };
        var signature = new FileSignature(
            Path.GetFullPath(filePath),
            refined.FileLength,
            refined.LastWriteTimeUtc);
        Cache[signature] = refined;
        return refined;
    }

    internal static void ClearCache() => Cache.Clear();

    private static CsvEncodingDetectionResult DetectCore(FileSignature signature)
    {
        var bytes = ReadSample(signature.Path, signature.Length);
        var bom = DetectBom(bytes);
        if (bom is not null)
        {
            return Result(bom.Value.Encoding, bom.Value.Name, "BOM", [], signature);
        }

        if (bytes.All(value => value is > 0 and < 0x80))
        {
            return Result(
                StrictUtf8(),
                "UTF-8",
                "ASCII compatible content is treated as UTF-8.",
                [],
                signature);
        }

        var candidates = new[]
        {
            Candidate("UTF-8", StrictUtf8(), bytes),
            Candidate("UTF-16 LE", StrictUnicode(bigEndian: false), bytes),
            Candidate("UTF-16 BE", StrictUnicode(bigEndian: true), bytes),
            Candidate("GB18030", StrictCodePage(54936), bytes),
            Candidate("Big5", StrictCodePage(950), bytes),
            Candidate("Shift-JIS", StrictCodePage(932), bytes),
            Candidate("Windows-1252", StrictCodePage(1252), bytes)
        }
        .Where(candidate => candidate.IsValid)
        .OrderByDescending(candidate => candidate.Score)
        .ToArray();

        if (candidates.Length == 0)
        {
            throw new DecoderFallbackException("CSV encoding could not be detected.");
        }

        var best = candidates[0];
        var ambiguous = candidates
            .Skip(1)
            .Where(candidate => best.Score - candidate.Score <= 15)
            .Select(candidate => candidate.Name)
            .ToArray();
        return Result(
            best.Encoding,
            best.Name,
            best.Name == "UTF-8"
                ? "Content is valid strict UTF-8."
                : "Selected by bounded character and CSV structure scoring.",
            ambiguous,
            signature);
    }

    private static byte[] ReadSample(string path, long length)
    {
        var count = (int)Math.Min(length, SampleSize);
        var bytes = new byte[count];
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);
        var read = 0;
        while (read < count)
        {
            var current = stream.Read(bytes, read, count - read);
            if (current == 0)
            {
                break;
            }

            read += current;
        }

        return read == bytes.Length ? bytes : bytes[..read];
    }

    private static (Encoding Encoding, string Name)? DetectBom(ReadOnlySpan<byte> bytes)
    {
        if (HasPrefix(bytes, 0x00, 0x00, 0xFE, 0xFF))
        {
            return (new UTF32Encoding(true, true, true), "UTF-32 BE");
        }

        if (HasPrefix(bytes, 0xFF, 0xFE, 0x00, 0x00))
        {
            return (new UTF32Encoding(false, true, true), "UTF-32 LE");
        }

        if (HasPrefix(bytes, 0xEF, 0xBB, 0xBF))
        {
            return (new UTF8Encoding(true, true), "UTF-8 BOM");
        }

        if (HasPrefix(bytes, 0xFF, 0xFE))
        {
            return (new UnicodeEncoding(false, true, true), "UTF-16 LE");
        }

        if (HasPrefix(bytes, 0xFE, 0xFF))
        {
            return (new UnicodeEncoding(true, true, true), "UTF-16 BE");
        }

        return null;
    }

    private static bool HasPrefix(ReadOnlySpan<byte> bytes, params byte[] prefix) =>
        bytes.Length >= prefix.Length && bytes[..prefix.Length].SequenceEqual(prefix);

    private static EncodingCandidate Candidate(string name, Encoding encoding, byte[] bytes)
    {
        try
        {
            var text = encoding.GetString(bytes);
            return new EncodingCandidate(name, encoding, true, ScoreText(text, name));
        }
        catch (DecoderFallbackException exception)
        {
            if (exception.Index >= 0 &&
                bytes.Length - exception.Index <= 4 &&
                bytes.AsSpan(exception.Index).ToArray().All(value => value >= 0x80))
            {
                try
                {
                    var text = encoding.GetString(bytes, 0, exception.Index);
                    return new EncodingCandidate(name, encoding, true, ScoreText(text, name));
                }
                catch (DecoderFallbackException)
                {
                }
            }
        }

        return new EncodingCandidate(name, encoding, false, double.MinValue);
    }

    private static double ScoreTemplates(
        byte[] bytes,
        Encoding encoding,
        IReadOnlyList<CsvTemplate> templates)
    {
        string text;
        try
        {
            text = encoding.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return double.MinValue;
        }

        var best = 0d;
        foreach (var template in templates)
        {
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Skip(template.HeaderRowCount)
                .Take(100)
                .ToArray();
            if (lines.Length == 0)
            {
                continue;
            }

            var successful = 0;
            foreach (var line in lines)
            {
                try
                {
                    _ = CsvFrameRowParser.Parse(line, template);
                    successful++;
                }
                catch (CsvRowParseException)
                {
                }
                catch (FormatException)
                {
                }
            }

            best = Math.Max(best, successful / (double)lines.Length);
        }

        return best;
    }

    private static Encoding? ResolveDisplayEncoding(string name) => name switch
    {
        "UTF-8" or "UTF-8 BOM" => StrictUtf8(),
        "UTF-16 LE" => StrictUnicode(bigEndian: false),
        "UTF-16 BE" => StrictUnicode(bigEndian: true),
        "UTF-32 LE" => new UTF32Encoding(false, false, true),
        "UTF-32 BE" => new UTF32Encoding(true, false, true),
        "GB18030" => StrictCodePage(54936),
        "Big5" => StrictCodePage(950),
        "Shift-JIS" => StrictCodePage(932),
        "Windows-1252" => StrictCodePage(1252),
        _ => null
    };

    private static double ScoreText(string text, string name)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var score = name == "UTF-8" ? 12d : 0d;
        var controls = 0;
        var nulls = 0;
        var printable = 0;
        var han = 0;
        var kana = 0;
        foreach (var character in text)
        {
            if (character == '\0')
            {
                nulls++;
            }
            else if (char.IsControl(character) && character is not '\r' and not '\n' and not '\t')
            {
                controls++;
            }
            else
            {
                printable++;
            }

            if (character is >= '\u4E00' and <= '\u9FFF')
            {
                han++;
            }
            else if (character is >= '\u3040' and <= '\u30FF')
            {
                kana++;
            }
        }

        score += printable * 20d / text.Length;
        score -= controls * 100d / text.Length;
        score -= nulls * 200d / text.Length;
        score += Math.Min(8, text.Count(character => character is ',' or ';' or '\t') * 0.05);
        score += Math.Min(4, text.Count(character => character is '\r' or '\n') * 0.05);
        if (name == "Shift-JIS")
        {
            score += kana > 0 ? 16 : 0;
            score += kana * 20d / text.Length;
        }
        else if (name is "GB18030" or "Big5")
        {
            score += han * 6d / text.Length;
        }

        return score;
    }

    private static UTF8Encoding StrictUtf8() => new(false, true);

    private static UnicodeEncoding StrictUnicode(bool bigEndian) =>
        new(bigEndian, byteOrderMark: false, throwOnInvalidBytes: true);

    private static Encoding StrictCodePage(int codePage) =>
        Encoding.GetEncoding(
            codePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);

    private static CsvEncodingDetectionResult Result(
        Encoding encoding,
        string name,
        string reason,
        IReadOnlyList<string> ambiguous,
        FileSignature signature) =>
        new(
            encoding,
            name,
            reason,
            ambiguous,
            signature.Length,
            signature.LastWriteTimeUtc);

    private readonly record struct FileSignature(
        string Path,
        long Length,
        DateTime LastWriteTimeUtc);

    private readonly record struct EncodingCandidate(
        string Name,
        Encoding Encoding,
        bool IsValid,
        double Score);
}
