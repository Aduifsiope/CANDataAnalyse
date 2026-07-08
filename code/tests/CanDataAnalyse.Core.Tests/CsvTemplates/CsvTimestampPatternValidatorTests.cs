using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTimestampPatternValidatorTests
{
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
    public void RejectsPatternForNumericTimestamp()
    {
        var result = CsvTimestampPatternValidator.Validate(
            CsvTimestampFormat.RelativeNumber,
            "yyyy-MM-dd",
            "0");

        Assert.That(result.IsValid, Is.False);
    }
}
