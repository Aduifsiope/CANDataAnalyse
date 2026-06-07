using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

internal static class CsvRecordReader
{
    public static IReadOnlyList<string> Parse(string line, char delimiter)
    {
        var fields = new List<string>();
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
                fields.Add(field.ToString());
                field.Clear();
                continue;
            }

            field.Append(character);
        }

        if (insideQuotes)
        {
            throw new FormatException("CSV 行包含未闭合的引号。");
        }

        fields.Add(field.ToString());
        return fields;
    }
}
