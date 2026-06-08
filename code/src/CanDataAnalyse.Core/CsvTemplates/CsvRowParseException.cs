namespace CanDataAnalyse.Core.CsvTemplates;

internal sealed class CsvRowParseException : FormatException
{
    public CsvRowParseException(string fieldName, string? rawValue, string message)
        : base(message)
    {
        FieldName = fieldName;
        RawValue = rawValue ?? string.Empty;
    }

    public string FieldName { get; }

    public string RawValue { get; }
}
