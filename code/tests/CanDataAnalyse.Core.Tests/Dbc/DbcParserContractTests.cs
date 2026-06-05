using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class DbcParserContractTests
{
    [Test]
    public void ParseResultExposesDatabaseAndDiagnostics()
    {
        var database = new CanDatabase(Array.Empty<CanMessageDefinition>());
        var diagnostic = new DbcParseDiagnostic(DbcDiagnosticSeverity.Warning, "W001", "Multiplexed signal is not decoded.", 12);

        var result = new DbcParseResult(database, new[] { diagnostic });

        Assert.That(result.Database, Is.SameAs(database));
        Assert.That(result.Diagnostics, Has.Count.EqualTo(1));
        Assert.That(result.Diagnostics[0].Code, Is.EqualTo("W001"));
    }
}
