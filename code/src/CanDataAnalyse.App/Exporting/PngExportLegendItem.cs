namespace CanDataAnalyse.App.Exporting;

public sealed record PngExportLegendItem(
    string Label,
    string Color,
    double LineWidth = 1.5d);

