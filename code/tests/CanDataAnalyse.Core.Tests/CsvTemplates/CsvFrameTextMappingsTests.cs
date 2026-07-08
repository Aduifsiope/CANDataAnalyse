using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvFrameTextMappingsTests
{
    [Test]
    public void LegacyTemplateGetsDefaultFrameAliases()
    {
        var path = WriteTemplate(
            """
            {
              "Name": "legacy",
              "Encoding": "Utf8",
              "Delimiter": ",",
              "HeaderRowCount": 1,
              "Columns": {
                "Timestamp": 1,
                "CanId": 2,
                "Dlc": 3,
                "Data": 4,
                "DataColumns": null,
                "Channel": null,
                "Direction": null,
                "FrameFormat": null,
                "FrameKind": null
              },
              "TimestampFormat": "RelativeNumber",
              "CanIdFormat": "Hexadecimal",
              "DlcFormat": "DecimalOrHexadecimal",
              "DataFormat": "SingleColumnHexBytes",
              "TimeUnit": "Seconds",
              "TimestampPattern": null
            }
            """);

        var template = new CsvTemplateSerializer().Load(path);

        Assert.Multiple(() =>
        {
            Assert.That(
                template.EffectiveFrameTextMappings.ParseFormat(" standard "),
                Is.EqualTo(CanFrameFormat.Standard));
            Assert.That(
                template.EffectiveFrameTextMappings.ParseFormat("EXTEND"),
                Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(
                template.EffectiveFrameTextMappings.ParseKind("data"),
                Is.EqualTo(CanFrameKind.Data));
        });
    }

    [Test]
    public void AliasCannotMapToTwoTargets()
    {
        var mappings = CsvFrameTextMappings.Default with
        {
            StandardFrameAliases = ["frame"],
            ExtendedFrameAliases = [" FRAME "]
        };

        var exception = Assert.Throws<CsvTemplateValidationException>(
            mappings.Validate);

        Assert.That(exception!.Message, Does.Contain("frame").IgnoreCase);
    }

    [Test]
    public void CustomMappingsRoundTrip()
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.cantemplate");
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            FrameTextMappings = CsvFrameTextMappings.Default with
            {
                ExtendedFrameAliases = ["extend", "x-frame"],
                DataFrameAliases = ["payload"]
            }
        };

        var serializer = new CsvTemplateSerializer();
        serializer.Save(path, template);
        var restored = serializer.Load(path);

        Assert.Multiple(() =>
        {
            Assert.That(
                restored.EffectiveFrameTextMappings.ParseFormat("X-FRAME"),
                Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(
                restored.EffectiveFrameTextMappings.ParseKind("PAYLOAD"),
                Is.EqualTo(CanFrameKind.Data));
        });
    }

    private static string WriteTemplate(string json)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.cantemplate");
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return path;
    }
}
