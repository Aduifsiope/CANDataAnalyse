using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTimestampPatternValidatorTests
{
    [TestCase("yyyy/MM/dd HH:mm:ss.fff.uuu", CsvTimestampFormat.DateTimeText)]
    [TestCase("yyyy-M-d HH:mm:ss", CsvTimestampFormat.DateTimeText)]
    [TestCase("yyyy-M-d HH:mm:ss 'utc'", CsvTimestampFormat.DateTimeText)]
    [TestCase("HH:mm:ss.fff.uuu.XXX", CsvTimestampFormat.TimeOfDayText)]
    [TestCase("SSS.fff.uuu", CsvTimestampFormat.RelativeNumber)]
    public void InfersTimestampMeaningFromExactPattern(
        string pattern,
        CsvTimestampFormat expected)
    {
        var success = CsvTimestampPatternValidator.TryInferFormat(
            pattern,
            out var format,
            out var error);

        Assert.Multiple(() =>
        {
            Assert.That(success, Is.True, error);
            Assert.That(format, Is.EqualTo(expected));
        });
    }

    [Test]
    public void RejectsPatternThatMixesTotalSecondsWithClockTokens()
    {
        var success = CsvTimestampPatternValidator.TryInferFormat(
            "SSS-HH:mm:ss",
            out _,
            out var error);

        Assert.Multiple(() =>
        {
            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("不能"));
        });
    }

    [Test]
    public void AcceptsMatchingDateTimePatternAndSample()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.DateTimeText,
            "'['yyyy-MM-dd HH:mm:ss.fff']'",
            "[2026-06-30 16:12:20.484]");

        Assert.That(result.IsValid, Is.True, result.ErrorMessage);
    }

    [Test]
    public void RejectsSampleThatDoesNotMatchExactly()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.DateTimeText,
            "yyyy-MM-dd HH:mm:ss.fff",
            "2026/06/30 16:12:20.484");

        Assert.Multiple(() =>
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("样例"));
        });
    }

    [Test]
    public void AcceptsStructuredRelativePatternWithIgnoredCharacters()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.RelativeNumber,
            "SSS.fff.uuu.XXX",
            "039.287.020.abc");

        Assert.That(result.IsValid, Is.True, result.ErrorMessage);
    }

    [TestCase("yyyy-M-d HH:mm:ss", "2026-9-5 14:05:12")]
    [TestCase("yyyy-MM-dd HH:mm:ss 'utc'", "2026-09-05 14:05:12 utc")]
    [TestCase("yyyy-M-d HH:mm:ss 'utc'", "2026-9-5 14:05:12 utc")]
    [TestCase("yyyy-M-d HH:mm:ss \"utc\"", "2026-9-5 14:05:12 utc")]
    [TestCase(@"yyyy-M-d HH:mm:ss \u", "2026-9-5 14:05:12 u")]
    public void ParsesLegacyDatePatternWithLiteralExtendedTokenLetter(
        string pattern,
        string sample)
    {
        var inferred = CsvTimestampPatternValidator.TryInferFormat(
            pattern,
            out var format,
            out var error);
        var validation = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.DateTimeText,
            pattern,
            sample);

        Assert.Multiple(() =>
        {
            Assert.That(inferred, Is.True, error);
            Assert.That(format, Is.EqualTo(CsvTimestampFormat.DateTimeText));
            Assert.That(validation.IsValid, Is.True, validation.ErrorMessage);
        });
    }

    [Test]
    public void AcceptsCompleteDateTimePatternWithMicrosecondsAndIgnoredCharacters()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.DateTimeText,
            "yyyy/MM/dd HH:mm:ss.fff.uuu.XXX",
            "2026/09/22 14:05:12.123.456.abc");

        Assert.That(result.IsValid, Is.True, result.ErrorMessage);
    }

    [Test]
    public void AcceptsMicrosecondPatternWithDoubleQuotedLiteral()
    {
        const string pattern = "yyyy-MM-dd\"T\"HH:mm:ss.uuu";
        const string sample = "2026-09-05T14:05:12.123";

        var inferred = CsvTimestampPatternValidator.TryInferFormat(
            pattern,
            out var format,
            out var error);
        var validation = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.DateTimeText,
            pattern,
            sample);

        Assert.Multiple(() =>
        {
            Assert.That(inferred, Is.True, error);
            Assert.That(format, Is.EqualTo(CsvTimestampFormat.DateTimeText));
            Assert.That(validation.IsValid, Is.True, validation.ErrorMessage);
        });
    }

    [Test]
    public void AcceptsTimeOfDayPatternWithMicrosecondsAndIgnoredCharacters()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.TimeOfDayText,
            "HH:mm:ss.fff.uuu.XXX",
            "14:05:12.123.456.abc");

        Assert.That(result.IsValid, Is.True, result.ErrorMessage);
    }

    [TestCase("24:00:00.000.000")]
    [TestCase("14:70:12.123.456")]
    [TestCase("14:05:60.123.456")]
    public void RejectsOutOfRangeClockPartsInsteadOfNormalizingThem(string sample)
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.TimeOfDayText,
            "HH:mm:ss.fff.uuu",
            sample);

        Assert.That(result.IsValid, Is.False, sample);
    }

    [Test]
    public void ParsesCommonMillisecondTimeOfDayPatternWithoutMicroseconds()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.TimeOfDayText,
            "HH:mm:ss.fff",
            "14:05:12.123");
        Assert.That(result.IsValid, Is.True, result.ErrorMessage);
    }

    [TestCase("24:00:00.000")]
    [TestCase("14:70:12.123")]
    [TestCase("14:05:60.123")]
    public void RejectsOutOfRangeClockPartsInMillisecondPattern(string sample)
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.TimeOfDayText,
            "HH:mm:ss.fff",
            sample);

        Assert.That(result.IsValid, Is.False, sample);
    }
}
