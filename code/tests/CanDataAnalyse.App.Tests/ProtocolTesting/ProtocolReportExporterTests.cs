using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolReportExporterTests
{
    [TestCase(AppLanguage.SimplifiedChinese)]
    [TestCase(AppLanguage.English)]
    public async Task BothReportsUseFrozenResultsPhysicalValuesAndTheirOwnLanguage(AppLanguage language)
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var before = await File.ReadAllBytesAsync(Path.Combine(input.Saved.DirectoryPath, "completion.json"));
        var request = new ProtocolReportRequest(input.Saved.DirectoryPath, Path.Combine(input.Root, "reports"), "demo", language, true, true);
        var result = await new ProtocolReportExporter().ExportAsync(request);
        Assert.That(result.Files.Select(Path.GetExtension), Is.EquivalentTo(new[] { ".xlsx", ".pdf" }));
        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "report.json")));
        Assert.That(manifest.RootElement.GetProperty("RunId").GetGuid(), Is.EqualTo(input.Saved.Summary.RunId));
        Assert.That(manifest.RootElement.GetProperty("ReportLanguage").GetString(), Is.EqualTo(language.ToCultureName()));
        Assert.That(input.Saved.Summary.Timing, Is.Not.Null);
        Assert.That(input.Saved.Summary.Environment!.DeviceName, Is.EqualTo("evidence device"));
        Assert.That(input.Saved.Summary.Environment.ArbitrationBitrate, Is.EqualTo(500000));
        Assert.That(input.Saved.Summary.Coverage, Is.EqualTo(new ProtocolRunCoverage(0, .02m)));
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(input.Saved.DirectoryPath, "completion.json")), Is.EqualTo(before));
        using var archive = ZipFile.OpenRead(result.Files.Single(path => path.EndsWith(".xlsx", StringComparison.Ordinal)));
        var workbook = Read(archive, "xl/workbook.xml");
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Assert.That(workbook.Descendants(ns + "sheet").First().Attribute("name")!.Value, Is.EqualTo(language == AppLanguage.English ? "Run Overview" : "运行摘要"));
        var instances = Read(archive, "xl/worksheets/sheet4.xml");
        Assert.That(instances.Descendants(ns + "t").Select(element => element.Value), Does.Contain("IMMEDIATE_TARGET_MISMATCHED"));
        Assert.That(instances.Descendants(ns + "t").Select(element => element.Value), Does.Contain("11"));
        Assert.That(instances.Descendants(ns + "v").Any(value => value.Value == "0.01"), Is.True);
        Assert.That(Read(archive, "[Content_Types].xml").Descendants().All(element => element.Name.NamespaceName != ""), Is.True);
        Assert.That(new FileInfo(result.Files.Single(path => path.EndsWith(".pdf", StringComparison.Ordinal))).Length, Is.GreaterThan(5000));
        var pdfBytes = await File.ReadAllBytesAsync(result.Files.Single(path => path.EndsWith(".pdf", StringComparison.Ordinal)));
        Assert.That(System.Text.Encoding.Latin1.GetString(pdfBytes), Does.Not.Contain("/DCTDecode"), "Evidence curves must use lossless images, not zero-quality JPEG.");
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-phase-5", language.ToCultureName()); Directory.CreateDirectory(output);
        foreach (var file in Directory.GetFiles(result.DirectoryPath)) File.Copy(file, Path.Combine(output, Path.GetFileName(file)), true);
    }

    [Test]
    public async Task ExcelOnlyNeverGeneratesPdfAndConflictingExportsDoNotOverwrite()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var request = new ProtocolReportRequest(input.Saved.DirectoryPath, Path.Combine(input.Root, "reports"), "Case:Result?", AppLanguage.English, true, false);
        var first = await new ProtocolReportExporter().ExportAsync(request);
        var content = await File.ReadAllBytesAsync(first.Files.Single());
        var second = await new ProtocolReportExporter().ExportAsync(request);
        Assert.That(Path.GetFileName(first.DirectoryPath), Is.EqualTo("Case_Result_"));
        Assert.That(second.DirectoryPath, Is.EqualTo(first.DirectoryPath + "_01"));
        Assert.That(Directory.GetFiles(second.DirectoryPath).Any(path => path.EndsWith(".pdf", StringComparison.Ordinal)), Is.False);
        Assert.That(await File.ReadAllBytesAsync(first.Files.Single()), Is.EqualTo(content));
        Assert.That(Directory.GetDirectories(request.OutputParent, ".report-*"), Is.Empty);
    }

    [Test]
    public async Task NoFormatsOrCancellationCannotLeaveAnyPartialReport()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var parent = Path.Combine(input.Root, "reports");
        var request = new ProtocolReportRequest(input.Saved.DirectoryPath, parent, "demo", AppLanguage.English, false, false);
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await new ProtocolReportExporter().ExportAsync(request));
        Assert.That(error!.Message, Is.EqualTo("REPORT_FORMAT_REQUIRED")); Assert.That(Directory.Exists(parent), Is.False);
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAsync<OperationCanceledException>(async () => await new ProtocolReportExporter().ExportAsync(request with { Excel = true }, cancel.Token, new CancelProgress(cancel)));
        Assert.That(Directory.GetFileSystemEntries(parent), Is.Empty);
    }

    [Test]
    public async Task InvalidEvidenceDoesNotPublishTheAlreadyWrittenExcelReport()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var parent = Path.Combine(input.Root, "reports");
        var dbc = Path.Combine(input.Root, "wrong.dbc"); await File.WriteAllTextAsync(dbc, "wrong");
        var request = new ProtocolReportRequest(input.Saved.DirectoryPath, parent, "demo", AppLanguage.English, true, true) { DbcPath = dbc };
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await new ProtocolReportExporter().ExportAsync(request));
        Assert.That(error!.Message, Is.EqualTo("REPORT_EVIDENCE_UNAVAILABLE"));
        Assert.That(Directory.GetFileSystemEntries(parent), Is.Empty);
    }

    [Test]
    public async Task PdfOnlyAndOptionalPassedEvidenceProduceIndependentFiles()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false, mismatch: false);
        var request = new ProtocolReportRequest(input.Saved.DirectoryPath, Path.Combine(input.Root, "reports"), "passed", AppLanguage.English, false, true);
        var summary = await new ProtocolReportExporter().ExportAsync(request);
        var expanded = await new ProtocolReportExporter().ExportAsync(request with { IncludePassedEvidence = true });
        Assert.That(summary.Files, Has.Count.EqualTo(1));
        Assert.That(new FileInfo(expanded.Files.Single()).Length, Is.GreaterThan(new FileInfo(summary.Files.Single()).Length));
    }

    [Test]
    public async Task LongDecimalsAndUserFormulaLikeNamesAreWrittenAsExactLiteralText()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var definition = input.Definition with { Name = "=HYPERLINK(\"bad\")", Rules = [input.Definition.Rules[0] with
            { Target = input.Definition.Rules[0].Target with { Tolerance = TestOperand.Numeric(.25) } }] };
        var summary = input.Saved.Summary with { CaseContentHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(definition)) };
        var stored = Path.Combine(input.Root, "precision");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(stored, summary.RunId, definition))
        {
            await writer.AppendAssertionAsync(input.Assertion with { Target = input.Assertion.Target! with { NumericValue = 1.2345678901234567890123456789m } });
            await writer.CompleteAsync(summary);
        }
        var result = await new ProtocolReportExporter().ExportAsync(new(stored, Path.Combine(input.Root, "reports"), "precision", AppLanguage.English, true, false)
            { DbcPath = Path.Combine(input.Saved.DirectoryPath, "dbc.snapshot.dbc") });
        using var archive = ZipFile.OpenRead(result.Files.Single()); XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var sheet = Read(archive, "xl/worksheets/sheet4.xml");
        Assert.That(sheet.Descendants(ns + "t").Select(element => element.Value), Does.Contain("1.2345678901234567890123456789"));
        Assert.That(sheet.Descendants(ns + "t").Any(element => element.Value.Contains("Tolerance: 0.25", StringComparison.Ordinal)), Is.True);
        Assert.That(Read(archive, "xl/worksheets/sheet1.xml").Descendants(ns + "t").Select(element => element.Value), Does.Contain(definition.Name));
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)))
            Assert.That(Read(archive, entry.FullName).Descendants(ns + "f"), Is.Empty);
    }

    [Test]
    public async Task AtomicDirectoryCommitWaitsForATemporaryWindowsFileLockAndCanBeCanceled()
    {
        var root = Path.Combine(Path.GetTempPath(), "report-lock-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var stage = Path.Combine(root, "stage"); var target = Path.Combine(root, "target"); Directory.CreateDirectory(stage);
            var stream = new FileStream(Path.Combine(stage, "report.pdf"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                var commit = ProtocolReportExporter.CommitDirectoryAsync(stage, target, CancellationToken.None);
                await Task.Delay(100); Assert.That(commit.IsCompleted, Is.False);
                stream.Dispose(); await commit; Assert.That(Directory.Exists(target), Is.True);
            }
            finally { stream.Dispose(); }
            Directory.CreateDirectory(stage);
            using var locked = new FileStream(Path.Combine(stage, "report.pdf"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var cancel = new CancellationTokenSource(80);
            Assert.ThrowsAsync<TaskCanceledException>(async () => await ProtocolReportExporter.CommitDirectoryAsync(stage, Path.Combine(root, "canceled"), cancel.Token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public async Task SpreadsheetRowSplitsRepeatHeadersAndPreserveEveryOverviewField()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        await using var reader = await ProtocolRunResultReader.OpenAsync(input.Saved.DirectoryPath);
        var request = new ProtocolReportRequest(reader.DirectoryPath, input.Root, "split", AppLanguage.English, true, false);
        var context = new ProtocolReportContext(reader, request, new(AppLanguage.English), DateTimeOffset.Now, null, CancellationToken.None);
        var path = Path.Combine(input.Root, "split.xlsx"); await ProtocolReportWorkbook.WriteAsync(path, context, 4);
        using var archive = ZipFile.OpenRead(path); XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var sheets = Read(archive, "xl/workbook.xml").Descendants(ns + "sheet").ToArray();
        var values = new List<string>();
        foreach (var sheet in sheets.Where(sheet => sheet.Attribute("name")!.Value.StartsWith("Run Overview", StringComparison.Ordinal)))
        {
            var rows = Read(archive, "xl/worksheets/sheet" + sheet.Attribute("sheetId")!.Value + ".xml").Descendants(ns + "row").ToArray();
            Assert.That(rows.Length, Is.LessThanOrEqualTo(4));
            Assert.That(rows[0].Descendants(ns + "t").Select(element => element.Value), Is.EqualTo(new[] { "Field", "Value" }));
            values.AddRange(rows.Skip(1).SelectMany(row => row.Descendants(ns + "t")).Select(element => element.Value));
        }
        Assert.That(values, Does.Contain(reader.Summary!.RunId.ToString()));
        Assert.That(values, Does.Contain("Test Started At")); Assert.That(values, Does.Contain("Interface Library Version"));
    }

    [Test]
    public async Task ReexportingInTwoLanguagesKeepsRunIdentityCountsAndDefaultNameSuffix()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var request = new ProtocolReportRequest(input.Saved.DirectoryPath, Path.Combine(input.Root, "reports"), "same", AppLanguage.English, true, false);
        var english = await new ProtocolReportExporter().ExportAsync(request);
        var chinese = await new ProtocolReportExporter().ExportAsync(request with { Language = AppLanguage.SimplifiedChinese });
        using var a = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(english.DirectoryPath, "report.json")));
        using var b = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(chinese.DirectoryPath, "report.json")));
        foreach (var field in new[] { "RunId", "Rules", "CaseContentHash", "DbcContentHash", "LogContentHash", "Coverage", "Timing" })
            Assert.That(a.RootElement.GetProperty(field).GetRawText(), Is.EqualTo(b.RootElement.GetProperty(field).GetRawText()), field);
        var name = ProtocolReportExporter.DefaultDirectoryName(input.Definition with { Name = new string('x', 300) }, input.Saved.Summary, new(AppLanguage.English));
        Assert.That(name, Does.EndWith(input.Saved.Summary.RunId.ToString("N")[..8])); Assert.That(name.Length, Is.LessThanOrEqualTo(160));
    }

    [Test]
    public async Task IndeterminateDecodeEvidenceExportsAsIndeterminateWithoutInventingAContinuousCurve()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false, shortPayload: true);
        var result = await new ProtocolReportExporter().ExportAsync(new(input.Saved.DirectoryPath, Path.Combine(input.Root, "reports"), "unknown", AppLanguage.English, true, true));
        Assert.That(result.Warnings.Any(warning => warning.EndsWith("REVIEW_DECODE_FAILED", StringComparison.Ordinal)), Is.True);
        using var archive = ZipFile.OpenRead(result.Files.Single(path => path.EndsWith(".xlsx", StringComparison.Ordinal)));
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Assert.That(Read(archive, "xl/worksheets/sheet4.xml").Descendants(ns + "t").Select(element => element.Value), Does.Contain("Indeterminate"));
    }

    [Test]
    public async Task PdfCurvesReuseTheMainChartGapPolicyAndKeepAllOriginalPoints()
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        var signal = review.Signals.Single(signal => signal.Reference.SignalName == "B");
        var samples = signal.Samples.Select((sample, index) => sample with { Seconds = index * 3m }).ToArray();
        var curve = ProtocolReportPdf.BuildCurve(signal, samples, new(0, 6));
        Assert.That(curve.RealTimesArray, Is.EqualTo(new double[] { 0, 3, 6 }));
        Assert.That(curve.LineValuesArray.Any(double.IsNaN), Is.True, "The PDF must not bridge a gap which the main chart leaves disconnected.");
    }
    private static XDocument Read(ZipArchive archive, string path) { using var stream = archive.GetEntry(path)!.Open(); return XDocument.Load(stream); }
    private sealed class CancelProgress(CancellationTokenSource cancellation) : IProgress<ProtocolReportProgress>
    { public void Report(ProtocolReportProgress value) => cancellation.Cancel(); }
}
