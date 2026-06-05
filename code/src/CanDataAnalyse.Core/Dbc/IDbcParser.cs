namespace CanDataAnalyse.Core.Dbc;

public interface IDbcParser
{
    DbcParseResult ParseFile(string filePath);
}
