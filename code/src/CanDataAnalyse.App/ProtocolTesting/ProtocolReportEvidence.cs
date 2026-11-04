using System.IO;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolReportEvidence
{
    public static bool Expand(ProtocolReportContext context, ProtocolAssertionResult row) =>
        row.Verdict is ProtocolAssertionVerdict.Violation or ProtocolAssertionVerdict.Indeterminate ||
        context.Request.IncludePassedEvidence && row.Verdict == ProtocolAssertionVerdict.Pass;

    public static async Task<(ProtocolEvidenceReview? Review, string? Failure)> LoadAsync(ProtocolReportContext context, ProtocolAssertionResult row)
    {
        try
        {
            var request = new ProtocolEvidenceReviewRequest(context.Reader.DirectoryPath, context.Definition, context.Summary, row)
                { InputDirectory = context.Request.InputDirectory, DbcPath = context.Request.DbcPath, CsvTemplate = context.Request.CsvTemplate };
            ProtocolEvidenceReview review;
            try { review = await ProtocolEvidenceReviewer.LoadAsync(request, context.Token).ConfigureAwait(false); }
            catch (InvalidDataException error) when (error.Message == "REVIEW_RESOURCE_LIMIT")
            {
                var centers = new[] { row.TriggerSeconds, row.ObservationSeconds ?? row.TriggerSeconds, row.DeadlineSeconds ?? row.ObservationSeconds ?? row.TriggerSeconds }.Distinct().Order().ToArray();
                review = await ProtocolEvidenceReviewer.LoadAsync(request with { DisplayWindows = centers.Select(center => new ProtocolEvidenceDisplayWindow(center - .25m, center + .25m)).ToArray() }, context.Token).ConfigureAwait(false);
            }
            foreach (var warning in review.Warnings) context.EvidenceWarnings.Add($"{row.RuleId}/{row.InstanceNumber}/{warning}");
            if (review.LeadingTruncated) context.EvidenceWarnings.Add($"{row.RuleId}/{row.InstanceNumber}/REVIEW_LEADING_TRUNCATED");
            if (review.TrailingTruncated) context.EvidenceWarnings.Add($"{row.RuleId}/{row.InstanceNumber}/REVIEW_TRAILING_TRUNCATED");
            return (review, null);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException || error is InvalidDataException && error.Message.Contains("HASH_MISMATCH", StringComparison.Ordinal))
        { throw new InvalidDataException("REPORT_EVIDENCE_UNAVAILABLE", error); }
        catch (Exception error) when (error is InvalidDataException or ProtocolInputException)
        { context.EvidenceWarnings.Add($"{row.RuleId}/{row.InstanceNumber}/{error.Message}"); return (null, error.Message); }
    }
}
