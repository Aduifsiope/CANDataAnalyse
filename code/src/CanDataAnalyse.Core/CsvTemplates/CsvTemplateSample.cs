using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvTemplateSample
{
    private CsvTemplateSample(IReadOnlyList<string> lines) => Lines = lines;

    public IReadOnlyList<string> Lines { get; }

    public static CsvTemplateSample Load(
        string filePath,
        Encoding encoding,
        int maximumHeaderRows,
        int candidateRowLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumHeaderRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(candidateRowLimit, 1);

        var lines = new List<string>(maximumHeaderRows + candidateRowLimit);
        using var reader = CsvTemplateFileReader.Open(filePath, encoding);
        var sourceLineCount = 0;
        var candidateRows = 0;
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sourceLineCount < maximumHeaderRows)
            {
                lines.Add(line);
                sourceLineCount++;
                continue;
            }

            sourceLineCount++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            lines.Add(line);
            candidateRows++;
            if (candidateRows >= candidateRowLimit)
            {
                break;
            }
        }

        return new CsvTemplateSample(lines);
    }
}
