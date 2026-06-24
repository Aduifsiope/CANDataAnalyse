using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

public static class CsvTemplateEncoding
{
    public static Encoding Resolve(CsvFileEncoding encoding) =>
        CsvFrameRowParser.ResolveEncoding(encoding);
}
