namespace CanDataAnalyse.Core.Domain;

public sealed record AnalysisProject
{
    public AnalysisProject(
        string? DbcFilePath,
        string? LogFilePath,
        string? CsvTemplatePath,
        IEnumerable<SelectedSignal> SelectedSignals,
        ChartDisplayMode DisplayMode)
    {
        ArgumentNullException.ThrowIfNull(SelectedSignals);

        this.DbcFilePath = DbcFilePath;
        this.LogFilePath = LogFilePath;
        this.CsvTemplatePath = CsvTemplatePath;
        this.SelectedSignals = SelectedSignals.ToArray();
        this.DisplayMode = DisplayMode;
    }

    public string? DbcFilePath { get; }

    public string? LogFilePath { get; }

    public string? CsvTemplatePath { get; }

    public IReadOnlyList<SelectedSignal> SelectedSignals { get; }

    public ChartDisplayMode DisplayMode { get; }

    public static AnalysisProject CreateEmpty()
    {
        return new AnalysisProject(
            DbcFilePath: null,
            LogFilePath: null,
            CsvTemplatePath: null,
            SelectedSignals: Array.Empty<SelectedSignal>(),
            DisplayMode: ChartDisplayMode.Overlay);
    }
}
