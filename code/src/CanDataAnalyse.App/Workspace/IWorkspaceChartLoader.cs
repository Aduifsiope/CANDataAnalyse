using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.App.Workspace;

public interface IWorkspaceChartLoader
{
    Task<ChartLogSeriesLoadResult> LoadAsync(
        CanDatabase database,
        LogParseRequest request,
        IEnumerable<SelectedSignal> selectedSignals,
        IProgress<LogParseProgress>? progress,
        CancellationToken cancellationToken);
}
