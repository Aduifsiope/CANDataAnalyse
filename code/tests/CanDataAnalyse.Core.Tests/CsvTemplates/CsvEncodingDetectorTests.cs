using System.Text;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.CsvTemplates;

public sealed class CsvEncodingDetectorTests
{
    [Test]
    public void DetectionApiDoesNotAcceptTemplates()
    {
        var detectMethods = typeof(CsvEncodingDetector)
            .GetMethods()
            .Where(method => method.Name == nameof(CsvEncodingDetector.Detect))
            .ToArray();

        Assert.That(detectMethods, Has.Length.EqualTo(1));
        Assert.That(
            detectMethods[0].GetParameters().Select(parameter => parameter.ParameterType),
            Is.EqualTo(new[] { typeof(string) }));
    }

    [Test]
    public void MissingFileIsNotReportedAsCached()
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"missing-{Guid.NewGuid():N}.csv");

        Assert.That(new CsvEncodingDetector().TryGetCached(path, out _), Is.False);
    }

    [Test]
    public void DetectsAsciiAsUtf8()
    {
        var path = WriteBytes(Encoding.ASCII.GetBytes("time,id,data\n1,100,11\n"));

        var result = new CsvEncodingDetector().Detect(path);

        Assert.That(result.DisplayName, Is.EqualTo("UTF-8"));
    }

    [TestCase("utf-8", "UTF-8 BOM")]
    [TestCase("utf-16", "UTF-16 LE")]
    [TestCase("utf-16BE", "UTF-16 BE")]
    [TestCase("utf-32", "UTF-32 LE")]
    public void BomHasHighestPriority(string encodingName, string expectedName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        var bytes = encoding.GetPreamble()
            .Concat(encoding.GetBytes("时间,ID\n1,100\n"))
            .ToArray();
        var path = WriteBytes(bytes);

        var result = new CsvEncodingDetector().Detect(path);

        Assert.That(result.DisplayName, Is.EqualTo(expectedName));
    }

    [Test]
    public void DetectsStrictUtf8WithoutBom()
    {
        var path = WriteBytes(new UTF8Encoding(false).GetBytes("时间,方向\n1,接收\n"));

        var result = new CsvEncodingDetector().Detect(path);

        Assert.That(result.DisplayName, Is.EqualTo("UTF-8"));
    }

    [Test]
    public void DetectsGb18030WithoutUsingLegacyTemplateSetting()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = WriteBytes(Encoding.GetEncoding(54936).GetBytes("时间,方向\n1,接收\n"));

        var result = new CsvEncodingDetector().Detect(path);

        Assert.That(result.DisplayName, Is.EqualTo("GB18030"));
        Assert.That(result.Encoding.GetString(File.ReadAllBytes(path)), Does.Contain("接收"));
    }

    [TestCase(950, "時間,方向\n1,接收\n", "Big5")]
    [TestCase(932, "時間,方向\n1,センサー受信\n", "Shift-JIS")]
    [TestCase(1252, "time,name\n1,café\n", "Windows-1252")]
    public void DetectsSupportedLegacyCodePages(
        int codePage,
        string content,
        string expectedName)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = WriteBytes(Encoding.GetEncoding(codePage).GetBytes(content));

        var result = new CsvEncodingDetector().Detect(path);

        Assert.That(result.DisplayName, Is.EqualTo(expectedName));
    }

    [TestCase(false, "UTF-16 LE")]
    [TestCase(true, "UTF-16 BE")]
    public void DetectsUtf16WithoutBom(bool bigEndian, string expectedName)
    {
        var encoding = new UnicodeEncoding(bigEndian, false, true);
        var path = WriteBytes(encoding.GetBytes("time,id,data\n1,100,11\n"));

        var result = new CsvEncodingDetector().Detect(path);

        Assert.That(result.DisplayName, Is.EqualTo(expectedName));
    }

    [Test]
    public void CacheIsInvalidatedWhenFileSignatureChanges()
    {
        var path = WriteBytes(Encoding.ASCII.GetBytes("a,b\n"));
        var detector = new CsvEncodingDetector();
        Assert.That(detector.TryGetCached(path, out _), Is.False);

        var first = detector.Detect(path);
        Assert.Multiple(() =>
        {
            Assert.That(detector.TryGetCached(path, out var cached), Is.True);
            Assert.That(cached, Is.SameAs(first));
        });

        File.AppendAllText(path, "1,2\n", Encoding.ASCII);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        Assert.That(detector.TryGetCached(path, out _), Is.False);

        var second = detector.Detect(path);

        Assert.That(second.FileLength, Is.GreaterThan(first.FileLength));
    }

    private static string WriteBytes(byte[] bytes)
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"encoding-{Guid.NewGuid():N}.csv");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
