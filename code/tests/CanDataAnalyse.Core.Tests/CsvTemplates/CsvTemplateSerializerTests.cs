using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTemplateSerializerTests
{
    [Test]
    public void SaveAndLoadRoundTripPreservesTemplate()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "roundtrip.cantemplate");
        var template = CsvTemplate.CreateCurrentSampleTemplate();
        var serializer = new CsvTemplateSerializer();

        serializer.Save(path, template);
        var loaded = serializer.Load(path);
        var json = File.ReadAllText(path);

        Assert.That(loaded, Is.EqualTo(template with { Encoding = CsvFileEncoding.Utf8 }));
        Assert.That(json, Does.Not.Contain("\"Encoding\""));
    }

    [Test]
    public void LoadRejectsMalformedJsonWithClearMessage()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "malformed.cantemplate");
        File.WriteAllText(path, "{not json");
        var serializer = new CsvTemplateSerializer();

        var exception = Assert.Throws<InvalidDataException>(() => serializer.Load(path));

        Assert.That(exception!.Message, Does.Contain("CSV 模板"));
    }

    [Test]
    public void OlderTemplateWithoutDataByteOrderDefaultsToFileOrder()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "legacy-order.cantemplate");
        var template = CsvTemplate.CreateCurrentSampleTemplate();
        var serializer = new CsvTemplateSerializer();
        serializer.Save(path, template);
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(
                ",\n  \"DataByteOrder\": \"AsWritten\"",
                string.Empty,
                StringComparison.Ordinal));

        var loaded = serializer.Load(path);

        Assert.That(loaded.DataByteOrder, Is.EqualTo(CsvDataByteOrder.AsWritten));
    }

    [Test]
    public void SaveAndLoadPreservesReversedSingleColumnData()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "reverse-order.cantemplate");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            DataByteOrder = CsvDataByteOrder.ReverseWholeFrame
        };
        var serializer = new CsvTemplateSerializer();

        serializer.Save(path, template);
        var loaded = serializer.Load(path);

        Assert.That(loaded.DataByteOrder, Is.EqualTo(CsvDataByteOrder.ReverseWholeFrame));
    }

    [Test]
    public void SaveAndLoadPreservesExtendedTemplateConfiguration()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "extended.cantemplate");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: null,
                DataColumns: new[] { 4, 5, 6, 7 },
                Channel: 8,
                Direction: 9),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Microseconds,
            TimestampPattern = "custom",
            CanIdFormat = CsvCanIdFormat.Decimal,
            DataFormat = CsvDataFormat.MultipleColumnsHexBytes
        };
        var serializer = new CsvTemplateSerializer();

        serializer.Save(path, template);
        var loaded = serializer.Load(path);

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Columns.DataColumns, Is.EqualTo(new[] { 4, 5, 6, 7 }));
            Assert.That(loaded.Columns.Channel, Is.EqualTo(8));
            Assert.That(loaded.TimestampFormat, Is.EqualTo(CsvTimestampFormat.RelativeNumber));
            Assert.That(loaded.TimeUnit, Is.EqualTo(CsvTimeUnit.Microseconds));
            Assert.That(loaded.CanIdFormat, Is.EqualTo(CsvCanIdFormat.Decimal));
            Assert.That(loaded.DataFormat, Is.EqualTo(CsvDataFormat.MultipleColumnsHexBytes));
        });
    }
}
