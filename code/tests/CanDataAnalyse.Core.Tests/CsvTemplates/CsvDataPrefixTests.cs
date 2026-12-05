using System.Text.Json.Nodes;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvDataPrefixTests
{
    private string root = null!;
    [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(), "csv-prefix-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void TearDown() { Directory.Delete(root, true); }

    [TestCase("x| A9 02 63 00 02 00 00 00     ")]
    [TestCase("  x|A902630002000000  ")]
    public async Task PrefixParsingAgreesAcrossPreviewMatchingAndFormalImport(string data)
    {
        var template = Template(true, "x|");
        var path = Csv(data, 8);
        var preview = new CsvPreviewParser().ParseFile(path, template, 100);
        Assert.That(preview.FailureCount, Is.Zero);
        Assert.That(preview.Rows.Single().Frame.Data, Is.EqualTo(new byte[] { 0xA9, 2, 0x63, 0, 2, 0, 0, 0 }));
        Assert.That(new CsvTemplateMatchValidator().Validate(path, template).Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
        var frames = new List<CanFrame>();
        var result = await new CsvLogFrameParser().ParseAsync(new(path, template), (frame, _) => { frames.Add(frame); return ValueTask.CompletedTask; });
        Assert.That(result.ErrorLines, Is.Zero); Assert.That(result.DataFrames, Is.EqualTo(1));
        Assert.That(frames.Single().Data, Is.EqualTo(preview.Rows.Single().Frame.Data));
    }

    [TestCase("A9 02", "前缀")]
    [TestCase("y| A9 02", "前缀")]
    [TestCase("X| A9 02", "前缀")]
    [TestCase("x| GG 02", "十六进制")]
    [TestCase("x| A9", "DLC")]
    [TestCase("x| A9 02 63", "DLC")]
    [TestCase("x| x| A9 02", "十六进制")]
    public void EnabledPrefixDoesNotHideMissingMarkersCorruptBytesOrWrongLength(string data, string reason)
    {
        var result = new CsvPreviewParser().ParseFile(Csv(data, 2), Template(true, "x|"), 100);
        Assert.That(result.SuccessCount, Is.Zero); Assert.That(result.FailureCount, Is.EqualTo(1));
        Assert.That(result.Failures.Single().FieldName, Is.EqualTo("Data"));
        Assert.That(result.Failures.Single().Reason, Does.Contain(reason));
    }

    [Test]
    public async Task OriginalDm528ExcelTimeAndPrefixedDataUseTheSameFormalPipeline()
    {
        var template = Template(true, "x|") with { Columns = new(2, 6, 9, 10),
            TimestampFormat = CsvTimestampFormat.TimeOfDayText, TimestampPattern = "=HH:mm:ss.fff" };
        var path = Path.Combine(root, "DM528.csv");
        File.WriteAllText(path, "序号,系统时间,时间标识,CAN通道,传输方向,ID号,帧类型,帧格式,长度,数据\n" +
            "0000000001,=\"03:49:14.375\",00007A3B,ch1,接收,0x0502,数据帧,标准帧,0x08,x| A9 02 63 00 02 00 00 00     \n");
        var preview = new CsvPreviewParser().ParseFile(path, template, 100);
        Assert.That(preview.FailureCount, Is.Zero); Assert.That(preview.SuccessCount, Is.EqualTo(1));
        var frames = new List<CanFrame>();
        var result = await new CsvLogFrameParser().ParseAsync(new(path, template), (frame, _) => { frames.Add(frame); return ValueTask.CompletedTask; });
        Assert.That(result.ErrorLines, Is.Zero); Assert.That(frames.Single().Id, Is.EqualTo(0x0502));
        Assert.That(frames.Single().Data, Is.EqualTo(new byte[] { 0xA9, 2, 0x63, 0, 2, 0, 0, 0 }));
        Assert.That(frames.Single().TimestampSeconds, Is.EqualTo(preview.Rows.Single().Frame.TimestampSeconds));
    }

    [TestCase(true, "x|", 0)]
    [TestCase(false, "", 0)]
    [TestCase(false, "x|", 1)]
    public void EmptyPayloadStillChecksTheConfiguredPrefix(bool enabled, string data, int failures)
    {
        var result = new CsvPreviewParser().ParseFile(Csv(data, 0), Template(enabled, "x|"), 100);
        Assert.That(result.FailureCount, Is.EqualTo(failures));
    }

    [Test]
    public void DisabledPrefixKeepsTheOldParsingBehavior()
    {
        var template = Template(false, "x|");
        Assert.That(new CsvPreviewParser().ParseFile(Csv("A9 02", 2), template, 100).SuccessCount, Is.EqualTo(1));
        Assert.That(new CsvPreviewParser().ParseFile(Csv("x| A9 02", 2), template, 100).FailureCount, Is.EqualTo(1));
    }

    [Test]
    public void ByteReversalHappensAfterRemovingThePrefix()
    {
        var template = Template(true, "x|") with { DataByteOrder = CsvDataByteOrder.ReverseWholeFrame };
        var result = new CsvPreviewParser().ParseFile(Csv("x| A9 02", 2), template, 100);
        Assert.That(result.FailureCount, Is.Zero);
        Assert.That(result.Rows.Single().Frame.Data, Is.EqualTo(new byte[] { 2, 0xA9 }));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("x|\n")]
    public void EnabledPrefixMustBeNonemptyAndSingleLine(string prefix)
    {
        Assert.Throws<InvalidDataException>(() => Template(true, prefix));
    }

    [Test]
    public void EnabledPrefixCannotBeAppliedToMultipleDataColumns()
    {
        var template = Template(true, "x|") with { DataFormat = CsvDataFormat.MultipleColumnsHexBytes,
            Columns = new(1, 2, 3, null, DataColumns: [4, 5]) };
        Assert.Throws<CsvTemplateValidationException>(template.Validate);
    }

    [Test]
    public void LegacyTemplatesHaveNoPrefixSettingsAndNeedNoMigration()
    {
        var serializer = new CsvTemplateSerializer(); var template = CsvTemplate.CreateCurrentSampleTemplate();
        var path = Path.Combine(root, "legacy.cantemplate"); serializer.Save(path, template);
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.That(json["UseDataPrefix"], Is.Null); Assert.That(json["DataPrefix"], Is.Null);
        var loaded = serializer.Load(path);
        Assert.That(loaded.UseDataPrefix, Is.False); Assert.That(loaded.DataPrefix, Is.Null);
        Assert.That(loaded, Is.EqualTo(template));
    }

    [Test]
    public void ExistingRepositoryTemplatesRemainReadableWithoutRewriting()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "assets"))) directory = directory.Parent;
        Assert.That(directory, Is.Not.Null);
        var templates = Directory.EnumerateFiles(Path.Combine(directory!.FullName, "assets"), "*.cantemplate", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(directory.FullName, "scripts"), "*.cantemplate", SearchOption.AllDirectories)).ToArray();
        Assert.That(templates, Is.Not.Empty);
        foreach (var path in templates)
        {
            var before = File.ReadAllBytes(path); var loaded = new CsvTemplateSerializer().Load(path);
            Assert.That(loaded.UseDataPrefix, Is.False, path); Assert.That(loaded.DataPrefix, Is.Null, path);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before), path);
        }
    }

    [Test]
    public void SavingAndReloadingPreservesPrefixSettings()
    {
        var serializer = new CsvTemplateSerializer(); var template = Template(true, "x|");
        var path = Path.Combine(root, "saved.cantemplate"); serializer.Save(path, template);
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.That(json["UseDataPrefix"]!.GetValue<bool>(), Is.True);
        Assert.That(json["DataPrefix"]!.GetValue<string>(), Is.EqualTo("x|"));
        Assert.That(serializer.Load(path), Is.EqualTo(template));
    }

    private CsvTemplate Template(bool enabled, string prefix)
    {
        var path = Path.Combine(root, "template.cantemplate"); var serializer = new CsvTemplateSerializer();
        serializer.Save(path, CsvTemplate.CreateCurrentSampleTemplate() with
        { Columns = new(1, 2, 3, 4), TimestampFormat = CsvTimestampFormat.RelativeNumber });
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["UseDataPrefix"] = enabled; json["DataPrefix"] = prefix;
        File.WriteAllText(path, json.ToJsonString()); return serializer.Load(path);
    }

    private string Csv(string data, int dlc)
    {
        var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, $"Time,ID,DLC,Data\n0,123,{dlc},{data}\n"); return path;
    }
}
