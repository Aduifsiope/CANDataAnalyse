namespace CanDataAnalyse.Core.Dbc;

public sealed record DbcParseDiagnostic(
    DbcDiagnosticSeverity Severity,
    string Code,
    string Message,
    int? LineNumber);
