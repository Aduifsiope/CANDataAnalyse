using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed record DbcParseResult
{
    public DbcParseResult(CanDatabase database, IEnumerable<DbcParseDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        Database = database;
        Diagnostics = diagnostics.ToArray();
    }

    public CanDatabase Database { get; }

    public IReadOnlyList<DbcParseDiagnostic> Diagnostics { get; }
}
