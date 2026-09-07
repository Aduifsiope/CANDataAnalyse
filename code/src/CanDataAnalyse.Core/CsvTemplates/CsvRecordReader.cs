using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

internal static class CsvRecordReader
{
    public static IReadOnlyList<string> Parse(string line, char delimiter)
    {
        if (TryParse(line, delimiter, out var fields, out var errorMessage))
        {
            return fields;
        }

        throw new FormatException(errorMessage);
    }

    public static bool TryParse(
        string line,
        char delimiter,
        out IReadOnlyList<string> fields,
        out string? errorMessage)
    {
        var parsedFields = new List<string>();
        var field = new StringBuilder();
        var insideQuotes = false;

        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '"')
            {
                if (insideQuotes && index + 1 < line.Length && line[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else
                {
                    insideQuotes = !insideQuotes;
                }

                continue;
            }

            if (character == delimiter && !insideQuotes)
            {
                parsedFields.Add(field.ToString());
                field.Clear();
                continue;
            }

            field.Append(character);
        }

        if (insideQuotes)
        {
            fields = Array.Empty<string>();
            errorMessage = "CSV 行包含未闭合的引号。";
            return false;
        }

        parsedFields.Add(field.ToString());
        fields = parsedFields;
        errorMessage = null;
        return true;
    }
}
