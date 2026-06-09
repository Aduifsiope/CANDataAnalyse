namespace CanDataAnalyse.App.Charting;

public sealed record ChartWorkspaceViewport(
    double StartSeconds,
    double EndSeconds,
    int PixelWidth);
