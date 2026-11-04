using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolReportRequest(string ResultDirectory, string OutputParent, string DirectoryName,
    AppLanguage Language, bool Excel, bool Pdf, bool IncludePassedEvidence = false)
{
    public string? InputDirectory { get; init; }
    public string? DbcPath { get; init; }
    public CsvTemplate? CsvTemplate { get; init; }
}
internal sealed record ProtocolReportProgress(string Stage, long Completed);
internal sealed record ProtocolReportResult(string DirectoryPath, Guid RunId, IReadOnlyList<string> Files)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

internal sealed class ProtocolReportExporter
{
    public Task<ProtocolReportResult> ExportAsync(ProtocolReportRequest request, CancellationToken token = default,
        IProgress<ProtocolReportProgress>? progress = null) => Task.Run<ProtocolReportResult>(async () =>
    {
        if (!request.Excel && !request.Pdf) throw new InvalidDataException("REPORT_FORMAT_REQUIRED");
        var text = new ProtocolReportText(request.Language);
        await using var reader = await ProtocolRunResultReader.OpenAsync(request.ResultDirectory, token).ConfigureAwait(false);
        if (!reader.IsFinalized || reader.Summary is not { } summary) throw new InvalidDataException("REPORT_FINAL_RESULT_REQUIRED");
        var parent = Path.GetFullPath(request.OutputParent); Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, ".report-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
        var exportedAt = DateTimeOffset.Now;
        var context = new ProtocolReportContext(reader, request, text, exportedAt, progress, token);
        try
        {
            var files = new List<string>();
            if (request.Excel)
            {
                await ProtocolReportWorkbook.WriteAsync(Path.Combine(stage, "report.xlsx"), context).ConfigureAwait(false);
                files.Add("report.xlsx");
            }
            if (request.Pdf)
            {
                await ProtocolReportPdf.WriteAsync(Path.Combine(stage, "report.pdf"), context).ConfigureAwait(false);
                files.Add("report.pdf");
            }
            var hashes = new Dictionary<string, string>();
            foreach (var file in files)
            {
                await using var stream = File.OpenRead(Path.Combine(stage, file));
                hashes[file] = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
            }
            await File.WriteAllBytesAsync(Path.Combine(stage, "report.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                FormatVersion = 1, summary.RunId, ReportLanguage = text.CultureName, ExportedAt = exportedAt,
                request.IncludePassedEvidence, summary.CaseContentHash, summary.DbcContentHash, summary.LogContentHash,
                summary.Timing, summary.Environment, summary.Coverage, summary.Verdict, summary.EndReason, summary.Rules,
                EvidenceWarnings = context.EvidenceWarnings.Order().ToArray(), Reports = hashes
            }, new JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var name = SanitizeDirectoryName(request.DirectoryName);
            for (var index = 0; ; index++)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(parent, name + (index == 0 ? "" : "_" + index.ToString("D2", CultureInfo.InvariantCulture)));
                try { await CommitDirectoryAsync(stage, target, token).ConfigureAwait(false); return new(target, summary.RunId, files.Select(file => Path.Combine(target, file)).ToArray()) { Warnings = context.EvidenceWarnings.Order().ToArray() }; }
                catch (IOException) when (Directory.Exists(target) || File.Exists(target)) { }
            }
        }
        finally
        {
            // Only remove the unique staging directory created by this export.
            if (Path.GetDirectoryName(stage) == parent && Path.GetFileName(stage).StartsWith(".report-", StringComparison.Ordinal) && Directory.Exists(stage))
                Directory.Delete(stage, true);
        }
    }, token);

    internal static async Task CommitDirectoryAsync(string source, string target, CancellationToken token)
    {
        // Native renderers and system scanners can briefly retain a Windows handle after a flush.
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { Directory.Move(source, target); return; }
            catch (IOException error) when (attempt < 6 && (error.HResult & 0xffff) is 5 or 32 or 33 && !Directory.Exists(target) && !File.Exists(target))
            { await Task.Delay(50 * (attempt + 1), token).ConfigureAwait(false); }
        }
    }

    public static string DefaultDirectoryName(TestCaseDefinition definition, ProtocolRunSummary summary, ProtocolReportText text)
    {
        var started = summary.Timing?.StartedAt ?? summary.Online?.StartedAt;
        var time = started?.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) ?? "time-unknown";
        var caseName = SanitizeDirectoryName(definition.Name);
        if (caseName.Length > 80) caseName = caseName[..(char.IsHighSurrogate(caseName[79]) ? 79 : 80)];
        return SanitizeDirectoryName($"{caseName}_{time}_{text.T("Test.RunVerdict." + summary.Verdict)}_{summary.RunId.ToString("N")[..8]}");
    }
    public static string SanitizeDirectoryName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        name = new string(name.Select(character => invalid.Contains(character) || char.IsControl(character) ? '_' : character).ToArray()).Trim().TrimEnd('.', ' ');
        if (name.Length > 160) name = name[..(char.IsHighSurrogate(name[159]) ? 159 : 160)].TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = "Report";
        var stem = name.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase)) name = "_" + name;
        return name;
    }
    public static string PreviewDirectory(string parent, string name)
    {
        var root = Path.GetFullPath(parent); var safe = SanitizeDirectoryName(name);
        for (var index = 0; ; index++)
        {
            var path = Path.Combine(root, safe + (index == 0 ? "" : "_" + index.ToString("D2", CultureInfo.InvariantCulture)));
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }
}

internal sealed record ProtocolReportContext(ProtocolRunResultReader Reader, ProtocolReportRequest Request, ProtocolReportText Text,
    DateTimeOffset ExportedAt, IProgress<ProtocolReportProgress>? Progress, CancellationToken Token)
{
    public HashSet<string> EvidenceWarnings { get; } = new(StringComparer.Ordinal);
    private long nextProgress;
    public ProtocolRunSummary Summary => Reader.Summary!;
    public TestCaseDefinition Definition => Reader.Definition;
    public IEnumerable<(string Key, object? Value)> Overview()
    {
        yield return ("Test.CaseName", Definition.Name); yield return ("Test.Version", Definition.UserVersion);
        yield return ("Test.RunId", Summary.RunId); yield return ("Test.Verdict", Text.T("Test.RunVerdict." + Summary.Verdict));
        yield return ("Report.StatusCode", Summary.Verdict); yield return ("Report.EndReason", Text.T("Test.End." + Summary.EndReason));
        yield return ("Report.EndCode", Summary.Online?.EndCode ?? Summary.EndReason.ToString());
        yield return ("Report.Language", Text.CultureName); yield return ("Report.Started", (object?)(Summary.Timing?.StartedAt ?? Summary.Online?.StartedAt) ?? Text.T("Report.Unrecorded"));
        yield return ("Report.Ended", (object?)(Summary.Timing?.EndedAt ?? Summary.Online?.StoppedAt) ?? Text.T("Report.Unrecorded")); yield return ("Report.Saved", (object?)Summary.Timing?.ResultsSavedAt ?? Text.T("Report.Unrecorded"));
        yield return ("Report.Exported", ExportedAt); yield return ("Test.CaseHash", Summary.CaseContentHash);
        yield return ("Report.CoverageStart", (object?)Summary.Coverage?.StartSeconds ?? Text.T("Report.Unrecorded"));
        yield return ("Report.CoverageEnd", (object?)Summary.Coverage?.EndSeconds ?? Text.T("Report.Unrecorded"));
        yield return ("Report.DbcHash", Summary.DbcContentHash); yield return ("Report.LogHash", Summary.LogContentHash);
        yield return ("Report.InputIntegrity", Summary.Online?.EvidenceComplete == false || Summary.InputIssueCount > 0 ? Text.T("Report.Incomplete") : Text.T("Report.SavedIdentity"));
        yield return ("Report.Environment", $"CAN Data Analysis {typeof(ProtocolReportExporter).Assembly.GetName().Version} / {Environment.OSVersion} / {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        yield return ("Report.TestEnvironment", Summary.Environment is { } environment ?
            $"CAN Data Analysis {environment.SoftwareVersion} / {environment.OperatingSystem} / {environment.Architecture}" : Text.T("Report.Unrecorded"));
        if (Summary.Environment is { } device)
        {
            yield return ("Report.Device", device.DeviceName); yield return ("Report.Adapter", device.AdapterType); yield return ("Report.DeviceInstance", device.DeviceInstanceId);
            yield return ("Report.Serial", device.SerialNumber); yield return ("Report.Hardware", device.HardwareVersion); yield return ("Report.Firmware", device.FirmwareVersion);
            yield return ("Report.Driver", device.DriverVersion); yield return ("Report.Library", device.InterfaceLibraryVersion);
            yield return ("Report.Bitrate", device.ArbitrationBitrate); yield return ("Report.DataBitrate", device.DataBitrate); yield return ("Report.ChannelMode", device.ChannelMode);
        }
        if (Summary.Online is { } online)
        { yield return ("Report.Session", online.SessionId); yield return ("Report.Recording", online.RecordingId); yield return ("Test.Online.Channel", "CAN" + (online.ChannelIndex + 1)); }
    }
    public async IAsyncEnumerable<ProtocolAssertionResult> Assertions()
    {
        for (long offset = 0; offset < Reader.AssertionCount;)
        {
            Token.ThrowIfCancellationRequested();
            var page = await Reader.ReadAssertionsPageAsync(offset, 100, cancellationToken: Token).ConfigureAwait(false);
            if (page.Entries.Count == 0) throw new InvalidDataException("REPORT_PAGE_EMPTY");
            foreach (var row in page.Entries) { Token.ThrowIfCancellationRequested(); yield return row; }
            offset += page.Entries.Count; Notify("Report.Instances", offset);
        }
    }
    public async IAsyncEnumerable<ProtocolTriggerAudit> Audits()
    {
        for (long offset = 0; offset < Reader.AuditCount;)
        {
            var page = await Reader.ReadAuditsPageAsync(offset, 100, cancellationToken: Token).ConfigureAwait(false);
            if (page.Entries.Count == 0) throw new InvalidDataException("REPORT_PAGE_EMPTY");
            foreach (var row in page.Entries) { Token.ThrowIfCancellationRequested(); yield return row; }
            offset += page.Entries.Count;
        }
    }
    public string RuleName(Guid id) => Definition.Rules.First(rule => rule.Id == id).Name;
    public void Notify(string stage, long completed)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp(); if (now < nextProgress) return;
        nextProgress = now + System.Diagnostics.Stopwatch.Frequency / 10;
        try { Progress?.Report(new(stage, completed)); } catch (Exception) { /* A UI observer cannot invalidate saved results. */ }
    }
}
