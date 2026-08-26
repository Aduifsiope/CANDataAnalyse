using System.Text;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTemplateSampleTests
{
    [Test]
    public void LoadedSampleCanBeReusedAfterSourceFileIsRemoved()
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"shared-sample-{Guid.NewGuid():N}.csv");
        File.WriteAllText(
            path,
            "time,id,dlc,data\n1,100,1,11\n2,100,1,22\n",
            new UTF8Encoding(false));
        var template = CreateTemplate();
        var sample = CsvTemplateSample.Load(
            path,
            Encoding.UTF8,
            maximumHeaderRows: 1,
            candidateRowLimit: 1000);
        File.Delete(path);

        var preflight = new CsvTemplateStructurePreflight().Check(sample, template);
        var match = new CsvTemplateMatchValidator().Validate(sample, template);

        Assert.Multiple(() =>
        {
            Assert.That(preflight.IsCompatible, Is.True);
            Assert.That(match.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(match.SuccessfulRows, Is.EqualTo(2));
        });
    }

    private static CsvTemplate CreateTemplate() =>
        new(
            "shared",
            CsvFileEncoding.Utf8,
            ",",
            1,
            new CsvColumnMappings(1, 2, 3, 4),
            CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes);
}
