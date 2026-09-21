using System.Text;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTemplateStructurePreflightTests
{
    [Test]
    public void AcceptsFirstCandidateRowWithAllMappedColumns()
    {
        var path = WriteUtf8(
            """
            time,id,dlc,data
            0,123,1,11
            """);

        var result = new CsvTemplateStructurePreflight().Check(
            path,
            RelativeTemplate());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsCompatible, Is.True, result.FailureReason);
            Assert.That(result.DetectedColumnCount, Is.EqualTo(4));
        });
    }

    [Test]
    public void RejectsWrongDelimiterBeforeSampling()
    {
        var path = WriteUtf8(
            """
            time;id;dlc;data
            0;123;1;11
            """);

        var result = new CsvTemplateStructurePreflight().Check(
            path,
            RelativeTemplate());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsCompatible, Is.False);
            Assert.That(result.FailureReason, Does.Contain("列"));
        });
    }

    [Test]
    public void RejectsMappedColumnBeyondDetectedColumnCount()
    {
        var path = WriteUtf8(
            """
            time,id,dlc
            0,123,1
            """);

        var result = new CsvTemplateStructurePreflight().Check(
            path,
            RelativeTemplate());

        Assert.That(result.IsCompatible, Is.False);
    }

    [Test]
    public void IgnoresInactiveDataColumnMappingMode()
    {
        var path = WriteUtf8(
            """
            time,id,dlc,data
            0,123,1,11
            """);
        var template = RelativeTemplate() with
        {
            Columns = RelativeTemplate().Columns with
            {
                DataColumns = [20, 21]
            }
        };

        var result = new CsvTemplateStructurePreflight().Check(path, template);

        Assert.That(result.IsCompatible, Is.True, result.FailureReason);
    }

    [Test]
    public void UsesDetectedEncodingInsteadOfLegacyTemplateEncoding()
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(
            path,
            "time,id,dlc,data\n0,123,1,11\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var template = RelativeTemplate() with
        {
            Encoding = CsvFileEncoding.Gbk
        };

        var result = new CsvTemplateStructurePreflight().Check(path, template);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsCompatible, Is.True);
            Assert.That(result.FailureCode, Is.EqualTo(CsvTemplateStructureFailureCode.None));
        });
    }

    [Test]
    public void RejectsNumericTimestampUnitThatConflictsWithHeader()
    {
        var path = WriteUtf8(
            """
            Time(ms),ID,DLC,Data
            36.1,123,1,11
            """);
        var template = RelativeTemplate() with
        {
            TimeUnit = CsvTimeUnit.Seconds
        };

        var result = new CsvTemplateStructurePreflight().Check(path, template);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsCompatible, Is.False);
            Assert.That(
                result.FailureCode,
                Is.EqualTo(CsvTemplateStructureFailureCode.TimestampUnitMismatch));
            Assert.That(result.FailureReason, Does.Contain("Time(ms)"));
            Assert.That(result.FailureReason, Does.Contain("毫秒"));
        });
    }

    [Test]
    public void AcceptsNumericTimestampUnitThatMatchesHeader()
    {
        var path = WriteUtf8(
            """
            Time(ms),ID,DLC,Data
            36.1,123,1,11
            """);
        var template = RelativeTemplate() with
        {
            TimeUnit = CsvTimeUnit.Milliseconds
        };

        var result = new CsvTemplateStructurePreflight().Check(path, template);

        Assert.That(result.IsCompatible, Is.True, result.FailureReason);
    }

    private static CsvTemplate RelativeTemplate() =>
        CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber
        };

    private static string WriteUtf8(string contents)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, contents, new UTF8Encoding(false));
        return path;
    }
}
