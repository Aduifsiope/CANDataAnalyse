using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Core.Dbc;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionReportRequest(string ResultDirectory, string OutputParent, string DirectoryName, bool Excel, bool Pdf)
{
    internal int WorkbookRowLimit { get; init; } = 1_048_576;
}

internal sealed class BmsInjectionReportExporter
{
    internal Task<ProtocolReportResult> ExportAsync(BmsInjectionReportRequest request, CancellationToken token = default,
        IProgress<string>? progress = null) => Task.Run(async () =>
    {
        if (!request.Excel && !request.Pdf) throw new InvalidDataException("REPORT_FORMAT_REQUIRED");
        token.ThrowIfCancellationRequested();
        var root = Path.GetFullPath(request.ResultDirectory);
        var guards = new List<FileStream>();
        string? stage = null;
        var parent = Path.GetFullPath(request.OutputParent);
        try
        {
            progress?.Report("正在校验保存结果与原始证据");
            if (!File.Exists(Path.Combine(root, "injection-completion.json"))) throw new InvalidDataException("REPORT_FINAL_RESULT_REQUIRED");
            foreach (var file in new[] { "injection-run.json", "injection-completion.json", "case.snapshot.json", "case.original.json", "dbc.snapshot.dbc", "injection-items.jsonl" })
                guards.Add(Open(file));
            using var identity = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "injection-run.json"), token).ConfigureAwait(false));
            if (identity.RootElement.TryGetProperty("SourceCase", out var source) && source.ValueKind != JsonValueKind.Null) guards.Add(Open("case.source.json"));
            var reopened = await BmsInjectionOnlineRunService.OpenAsync(root, token).ConfigureAwait(false);
            if (reopened.Completion is null) throw new InvalidDataException("REPORT_FINAL_RESULT_REQUIRED");
            var definition = reopened.Presentation!.Definition;
            var original = reopened.Presentation.OriginalDefinition;
            var database = new CustomDbcParser().ParseFile(Path.Combine(root, "dbc.snapshot.dbc")).Database;
            var data = BmsInjectionReportData.Create(original, definition, database, identity.RootElement, reopened, token);
            var exportedAt = DateTimeOffset.Now;
            Directory.CreateDirectory(parent);
            stage = Path.Combine(parent, ".injection-report-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            var files = new List<string>();
            if (request.Excel)
            {
                BmsInjectionReportWriter.Workbook(Path.Combine(stage, "injection-report.xlsx"), data, request.WorkbookRowLimit, token);
                files.Add("injection-report.xlsx"); progress?.Report("Excel 已生成");
            }
            if (request.Pdf)
            {
                token.ThrowIfCancellationRequested();
                BmsInjectionReportWriter.Pdf(Path.Combine(stage, "injection-report.pdf"), data, exportedAt, token);
                files.Add("injection-report.pdf"); progress?.Report("PDF 已生成");
            }
            var hashes = new Dictionary<string, string>();
            foreach (var file in files)
            {
                await using var stream = File.OpenRead(Path.Combine(stage, file));
                hashes[file] = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
            }
            var sourceHashes = new Dictionary<string, string>();
            foreach (var guard in guards)
            {
                guard.Position = 0;
                sourceHashes[Path.GetFileName(guard.Name)] = Convert.ToHexString(await SHA256.HashDataAsync(guard, token).ConfigureAwait(false)).ToLowerInvariant();
            }
            // Appended manual recordings are valid, but the saved evidence prefix must still match at publication.
            await BmsInjectionOnlineRunService.OpenAsync(root, token).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(stage, "report.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                FormatVersion = 1, ReportType = "BmsInjectionEngineeringSummary", data.RunId, data.Name, data.Verdict,
                ExportedAt = exportedAt, ReportLanguage = "zh-CN", ContainsExpandedCurves = false,
                EvidenceNotice = BmsInjectionReportData.EvidenceNotice, SourceResultDirectory = root,
                SourceFiles = sourceHashes, EvidenceFiles = reopened.Completion.EvidenceFiles, Reports = hashes
            }, new JsonSerializerOptions { WriteIndented = true }), token).ConfigureAwait(false);
            progress?.Report("正在发布报告");
            var name = ProtocolReportExporter.SanitizeDirectoryName(request.DirectoryName);
            for (var index = 0; ; index++)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(parent, name + (index == 0 ? "" : "_" + index.ToString("D2")));
                try
                {
                    await ProtocolReportExporter.CommitDirectoryAsync(stage, target, token).ConfigureAwait(false);
                    return new ProtocolReportResult(target, data.RunId, files.Select(file => Path.Combine(target, file)).ToArray());
                }
                catch (IOException) when (Directory.Exists(target) || File.Exists(target)) { }
            }
        }
        finally
        {
            foreach (var guard in guards) await guard.DisposeAsync().ConfigureAwait(false);
            if (stage is not null && Path.GetDirectoryName(stage) == parent && Path.GetFileName(stage).StartsWith(".injection-report-", StringComparison.Ordinal) && Directory.Exists(stage))
                Directory.Delete(stage, true);
        }
        FileStream Open(string name) => new(Path.Combine(root, name), FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
    }, token);
}
