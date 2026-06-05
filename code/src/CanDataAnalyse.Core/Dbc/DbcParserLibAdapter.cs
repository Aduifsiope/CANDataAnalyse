namespace CanDataAnalyse.Core.Dbc;

public sealed class DbcParserLibAdapter : IDbcParser
{
    private readonly CustomDbcParser parser = new();

    public DbcParseResult ParseFile(string filePath)
    {
        return parser.ParseFile(filePath);
    }
}
