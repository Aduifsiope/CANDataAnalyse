using System.Text;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvTemplateMatchValidatorTests
{
    [Test]
    public void PassesWhenNecessaryFieldsAreValidAndSuccessRateAtLeast95Percent()
    {
        var csv = WriteUtf8Csv(string.Join(
            Environment.NewLine,
            new[] { "time,id,dlc,data" }
                .Concat(Enumerable.Range(0, 95).Select(index => $"{index},0x123,1,11"))
                .Concat(Enumerable.Range(0, 5).Select(index => $"{100 + index},NOT_ID,1,11"))));

        var result = new CsvTemplateMatchValidator().Validate(csv, RelativeTemplate());

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(result.CandidateRows, Is.EqualTo(100));
            Assert.That(result.SuccessfulRows, Is.EqualTo(95));
            Assert.That(result.FailedRows, Is.EqualTo(5));
            Assert.That(result.SuccessRate, Is.EqualTo(0.95d).Within(0.0001));
            Assert.That(result.Issues.Single().FieldName, Is.EqualTo("CAN ID"));
            Assert.That(result.Issues.Single().Count, Is.EqualTo(5));
        });
    }

    [Test]
    public void FailsWhenSuccessRateBelow95Percent()
    {
        var csv = WriteUtf8Csv(string.Join(
            Environment.NewLine,
            new[] { "time,id,dlc,data" }
                .Concat(Enumerable.Range(0, 94).Select(index => $"{index},0x123,1,11"))
                .Concat(Enumerable.Range(0, 6).Select(index => $"{100 + index},NOT_ID,1,11"))));

        var result = new CsvTemplateMatchValidator().Validate(csv, RelativeTemplate());

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Failed));
            Assert.That(result.CandidateRows, Is.EqualTo(100));
            Assert.That(result.SuccessfulRows, Is.EqualTo(94));
            Assert.That(result.FailedRows, Is.EqualTo(6));
            Assert.That(result.Issues[0].FieldName, Is.EqualTo("CAN ID"));
        });
    }

    [Test]
    public void FailsWhenThereAreNoCandidateRows()
    {
        var csv = WriteUtf8Csv(
            """
            time,id,dlc,data

            """);

        var result = new CsvTemplateMatchValidator().Validate(csv, RelativeTemplate());

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Failed));
            Assert.That(result.CandidateRows, Is.Zero);
            Assert.That(result.SuccessRate, Is.Zero);
            Assert.That(result.Issues.Single().Message, Does.Contain("没有可参与验证的数据行"));
        });
    }

    [Test]
    public void FailsWhenNecessaryFieldMappingIsMissing()
    {
        var csv = WriteUtf8Csv(
            """
            time,id,dlc,data
            0,0x123,1,11
            """);
        var template = RelativeTemplate() with
        {
            DataFormat = CsvDataFormat.SingleColumnHexBytes,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: null)
        };

        var result = new CsvTemplateMatchValidator().Validate(csv, template);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Failed));
            Assert.That(result.CandidateRows, Is.Zero);
            Assert.That(result.Issues.Single().FieldName, Is.EqualTo("模板"));
            Assert.That(result.Issues.Single().Message, Does.Contain("Data"));
        });
    }

    [Test]
    public void ReadsOnlyFirstThousandCandidateRows()
    {
        var csv = WriteUtf8Csv(string.Join(
            Environment.NewLine,
            new[] { "time,id,dlc,data" }
                .Concat(Enumerable.Range(0, 1000).Select(index => $"{index},0x123,1,11"))
                .Concat(new[] { "1001,NOT_ID,1,11" })));

        var result = new CsvTemplateMatchValidator().Validate(csv, RelativeTemplate());

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(result.CandidateRows, Is.EqualTo(1000));
            Assert.That(result.SuccessfulRows, Is.EqualTo(1000));
            Assert.That(result.FailedRows, Is.Zero);
        });
    }

    [Test]
    public void RemoteAndErrorFramesCountAsSuccessfulMatchRows()
    {
        var csv = WriteUtf8Csv(
            """
            time,id,kind,dlc,data
            0,0x123,remote,0,
            1,0x124,error,0,
            """);
        var template = RelativeTemplate() with
        {
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 4,
                Data: 5,
                FrameKind: 3)
        };

        var result = new CsvTemplateMatchValidator().Validate(csv, template);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
            Assert.That(result.SuccessfulRows, Is.EqualTo(2));
            Assert.That(result.FailedRows, Is.Zero);
        });
    }

    [Test]
    public void UnknownFrameDescriptionIssuePreservesRawValue()
    {
        var csv = WriteUtf8Csv(
            """
            time,id,kind,dlc,data
            0,0x123,mystery,1,11
            """);
        var template = RelativeTemplate() with
        {
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 4,
                Data: 5,
                FrameKind: 3)
        };

        var result = new CsvTemplateMatchValidator().Validate(csv, template);

        Assert.Multiple(() =>
        {
            Assert.That(result.Issues, Has.Count.EqualTo(1));
            Assert.That(result.Issues[0].FieldName, Is.EqualTo("帧类型"));
            Assert.That(result.Issues[0].RawValue, Is.EqualTo("mystery"));
        });
    }

    [Test]
    public void ScoringRejectsUtf8BomWhenTemplateDeclaresGbk()
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(
            path,
            "time,id,dlc,data\n0,0x123,1,11\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var template = RelativeTemplate() with
        {
            Encoding = CsvFileEncoding.Gbk
        };

        var result = new CsvTemplateMatchValidator().Validate(path, template);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Failed));
            Assert.That(result.CandidateRows, Is.Zero);
            Assert.That(result.Issues.Single().FieldName, Is.EqualTo("文件编码"));
        });
    }

    private static CsvTemplate RelativeTemplate() =>
        CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            CanIdFormat = CsvCanIdFormat.Hexadecimal
        };

    private static string WriteUtf8Csv(string contents)
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, contents, new UTF8Encoding(false));
        return path;
    }
}
