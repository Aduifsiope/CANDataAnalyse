namespace CanDataAnalyse.App.Exporting;

public enum ExcelExportMode
{
    SampleTimeline,
    PerSecondSummary
}

public sealed record ExcelExportOptions(ExcelExportMode Mode)
{
    public static ExcelExportOptions Default { get; } =
        new(ExcelExportMode.SampleTimeline);

    public static ExcelExportOptions PerSecondSummary { get; } =
        new(ExcelExportMode.PerSecondSummary);
}
