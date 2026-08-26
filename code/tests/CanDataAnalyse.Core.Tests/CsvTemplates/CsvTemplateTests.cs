using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTemplateTests
{
    [Test]
    public void CurrentSampleTemplateMatchesExistingCsv()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate();

        Assert.Multiple(() =>
        {
            Assert.That(template.Name, Is.EqualTo("当前单列 Data"));
            Assert.That(template.Encoding, Is.EqualTo(CsvFileEncoding.Utf8));
            Assert.That(template.Delimiter, Is.EqualTo(","));
            Assert.That(template.HeaderRowCount, Is.EqualTo(1));
            Assert.That(template.Columns.Direction, Is.EqualTo(2));
            Assert.That(template.Columns.Timestamp, Is.EqualTo(3));
            Assert.That(template.Columns.CanId, Is.EqualTo(4));
            Assert.That(template.Columns.FrameFormat, Is.EqualTo(5));
            Assert.That(template.Columns.FrameKind, Is.EqualTo(6));
            Assert.That(template.Columns.Dlc, Is.EqualTo(7));
            Assert.That(template.Columns.Data, Is.EqualTo(8));
        });

        Assert.DoesNotThrow(template.Validate);
    }

    [TestCase("")]
    [TestCase(" ")]
    public void ValidateRejectsEmptyName(string name)
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Name = name };

        var exception = Assert.Throws<CsvTemplateValidationException>(template.Validate);

        Assert.That(exception!.Message, Does.Contain("模板名称"));
    }

    [Test]
    public void ValidateRejectsDuplicateRequiredColumns()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = CsvTemplate.CreateCurrentSampleTemplate().Columns with { Data = 7 }
        };

        var exception = Assert.Throws<CsvTemplateValidationException>(template.Validate);

        Assert.That(exception!.Message, Does.Contain("重复"));
    }

    [Test]
    public void ValidateRejectsMultiCharacterDelimiter()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Delimiter = ",," };

        var exception = Assert.Throws<CsvTemplateValidationException>(template.Validate);

        Assert.That(exception!.Message, Does.Contain("单个字符"));
    }

    [Test]
    public void ValidateIgnoresLegacyEncodingValue()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with { Encoding = (CsvFileEncoding)999 };

        Assert.DoesNotThrow(template.Validate);
    }

    [Test]
    public void ValidateAcceptsMultipleDataColumnsAndChannel()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: null,
                DataColumns: new[] { 4, 5, 6, 7, 8, 9, 10, 11 },
                Channel: 12),
            DataFormat = CsvDataFormat.MultipleColumnsHexBytes,
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Microseconds,
            CanIdFormat = CsvCanIdFormat.Decimal
        };

        Assert.DoesNotThrow(template.Validate);
    }

    [Test]
    public void ValidateRejectsWholeFrameReversalForMultipleDataColumns()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: null,
                DataColumns: new[] { 4, 5 }),
            DataFormat = CsvDataFormat.MultipleColumnsHexBytes,
            DataByteOrder = CsvDataByteOrder.ReverseWholeFrame
        };

        var exception = Assert.Throws<CsvTemplateValidationException>(template.Validate);

        Assert.That(exception!.Message, Does.Contain("单列 Data"));
    }
}
