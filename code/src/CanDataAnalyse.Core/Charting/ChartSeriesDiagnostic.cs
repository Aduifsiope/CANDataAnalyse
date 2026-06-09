using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Charting;

public sealed record ChartSeriesDiagnostic(
    SelectedSignal Signal,
    ChartSeriesDiagnosticCode Code,
    int? Index,
    string Message);
