namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvTemplateValidationException : Exception
{
    public CsvTemplateValidationException(string message)
        : base(message)
    {
    }
}
