using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Workspace;

public sealed class WorkspaceChartLoader : IWorkspaceChartLoader
{
    private readonly ChartLogSeriesLoader _loader = new();

    public Task<ChartLogSeriesLoadResult> LoadAsync(
        CanDatabase database,
        LogParseRequest request,
        IEnumerable<SelectedSignal> selectedSignals,
        IProgress<LogParseProgress>? progress,
        CancellationToken cancellationToken) =>
        _loader.LoadAsync(
            database,
            request,
            selectedSignals,
            progress,
            cancellationToken,
            OnlineAscRecordingSetLocator.Locate(request.FilePath) is { } volumes
                ? new RecordedAscLogFrameParser(volumes)
                : null);
}
