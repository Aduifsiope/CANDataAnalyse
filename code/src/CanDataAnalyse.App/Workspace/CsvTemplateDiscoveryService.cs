using System.IO;
using System.Text;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Workspace;

public sealed class CsvTemplateDiscoveryService : IDisposable
{
    private readonly CsvTemplateLibrary _library;
    private readonly CsvTemplateStructurePreflight _preflight;
    private readonly CsvTemplateMatchValidator _validator;
    private CancellationTokenSource? _activeCancellation;

    public CsvTemplateDiscoveryService(
        CsvTemplateLibrary library,
        CsvTemplateStructurePreflight? preflight = null,
        CsvTemplateMatchValidator? validator = null)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _preflight = preflight ?? new CsvTemplateStructurePreflight();
        _validator = validator ?? new CsvTemplateMatchValidator();
    }

    public async Task<CsvTemplateDiscoveryResult> DiscoverAsync(
        string csvPath,
        IProgress<CsvTemplateDiscoveryProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(csvPath);
        Cancel();
        _activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        var token = _activeCancellation.Token;

        try
        {
            return await Task.Run(
                () => DiscoverCore(csvPath, progress, token),
                CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            return CsvTemplateDiscoveryResult.Canceled();
        }
        catch (DecoderFallbackException exception)
        {
            var failure = new CsvTemplateCandidateResult(
                csvPath,
                Path.GetFileName(csvPath),
                null,
                false,
                null,
                exception.Message,
                CsvTemplateCandidateFailureKind.CsvFileUnreadable);
            return new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.NoMatch,
                null,
                Array.Empty<CsvTemplateCandidateResult>(),
                new[] { failure });
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidDataException or NotSupportedException)
        {
            var failure = new CsvTemplateCandidateResult(
                _library.DirectoryPath,
                "模板目录",
                null,
                false,
                null,
                exception.Message,
                CsvTemplateCandidateFailureKind.TemplateDirectoryUnavailable);
            return new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.NoMatch,
                null,
                Array.Empty<CsvTemplateCandidateResult>(),
                new[] { failure });
        }
    }

    public void Cancel()
    {
        _activeCancellation?.Cancel();
        _activeCancellation?.Dispose();
        _activeCancellation = null;
    }

    public void Dispose() => Cancel();

    private CsvTemplateDiscoveryResult DiscoverCore(
        string csvPath,
        IProgress<CsvTemplateDiscoveryProgress>? progress,
        CancellationToken cancellationToken)
    {
        var entries = _library.Discover();
        var validTemplates = entries
            .Where(entry => entry.IsValid && entry.Template is not null)
            .Select(entry => entry.Template!)
            .ToArray();
        var detection = new CsvEncodingDetector().Detect(csvPath);
        var sample = CsvTemplateSample.Load(
            csvPath,
            detection.Encoding,
            validTemplates.Length == 0
                ? 0
                : validTemplates.Max(template => template.HeaderRowCount),
            candidateRowLimit: 1000,
            cancellationToken);
        var candidates = new List<CsvTemplateCandidateResult>(entries.Count);
        progress?.Report(new CsvTemplateDiscoveryProgress(
            0,
            entries.Count,
            null));

        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            progress?.Report(new CsvTemplateDiscoveryProgress(
                index,
                entries.Count,
                entry.Name));

            CsvTemplateCandidateResult candidate;
            if (!entry.IsValid || entry.Template is null)
            {
                candidate = new CsvTemplateCandidateResult(
                    entry.FilePath,
                    entry.Name,
                    null,
                    false,
                    null,
                    entry.ErrorMessage ?? "模板无效。",
                    CsvTemplateCandidateFailureKind.InvalidTemplate);
            }
            else
            {
                var structure = _preflight.Check(
                    sample,
                    entry.Template,
                    cancellationToken);
                if (!structure.IsCompatible)
                {
                    candidate = new CsvTemplateCandidateResult(
                        entry.FilePath,
                        entry.Name,
                        entry.Template,
                        false,
                        null,
                        structure.FailureReason,
                        structure.FailureCode ==
                            CsvTemplateStructureFailureCode.EncodingMismatch
                            ? CsvTemplateCandidateFailureKind.EncodingMismatch
                            : CsvTemplateCandidateFailureKind.StructureMismatch,
                        structure.DetectedColumnCount,
                        structure.RequiredColumnCount);
                }
                else
                {
                    var match = _validator.Validate(
                        sample,
                        entry.Template,
                        candidateRowLimit: 1000,
                        cancellationToken);
                    candidate = new CsvTemplateCandidateResult(
                        entry.FilePath,
                        entry.Name,
                        entry.Template,
                        true,
                        match,
                        match.Status == CsvTemplateMatchStatus.Passed
                            ? null
                            : match.Issues.FirstOrDefault()?.Message,
                        match.Status == CsvTemplateMatchStatus.Passed
                            ? CsvTemplateCandidateFailureKind.None
                            : CsvTemplateCandidateFailureKind.MatchBelowThreshold);
                }
            }

            candidates.Add(candidate);
            progress?.Report(new CsvTemplateDiscoveryProgress(
                index + 1,
                entries.Count,
                entry.Name));
        }

        var matches = candidates
            .Where(candidate => candidate.IsMatch)
            .OrderByDescending(candidate => candidate.Match!.SuccessRate)
            .ThenByDescending(candidate => candidate.Match!.SuccessfulRows)
            .ToArray();
        if (matches.Length == 0)
        {
            return new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.NoMatch,
                null,
                Array.Empty<CsvTemplateCandidateResult>(),
                candidates);
        }

        var best = matches[0];
        var ties = matches
            .Where(candidate =>
                Math.Abs(
                    candidate.Match!.SuccessRate -
                    best.Match!.SuccessRate) < 1e-12 &&
                candidate.Match.SuccessfulRows ==
                best.Match.SuccessfulRows)
            .ToArray();
        return ties.Length == 1
            ? new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.Matched,
                best,
                Array.Empty<CsvTemplateCandidateResult>(),
                candidates)
            : new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.ChoiceRequired,
                null,
                ties,
                candidates);
    }
}
