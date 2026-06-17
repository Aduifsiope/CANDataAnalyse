using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.App.Workspace;

public sealed record WorkspaceGenerationResult(
    IReadOnlyList<ChartSeriesSource> Sources,
    LogParseSummary ParseSummary,
    SignalDecodingSummary DecodingSummary,
    bool IsStale = false);
