using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class BmsInjectionReportWriter
{
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal static void Workbook(string path, BmsInjectionReportData data, int rowLimit, CancellationToken token)
    {
        if (rowLimit is < 2 or > 1_048_576) throw new ArgumentOutOfRangeException(nameof(rowLimit));
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var sheets = data.Tables.SelectMany(table => table.Rows.Count == 0 ? new[] { table } : table.Rows.Chunk(rowLimit - 1)
            .Select((rows, index) => table with { Name = table.Name + (index == 0 ? "" : "_" + (index + 1)), Rows = rows })).ToArray();
        for (var index = 0; index < sheets.Length; index++)
        {
            token.ThrowIfCancellationRequested(); var sheet = sheets[index];
            Write($"xl/worksheets/sheet{index + 1}.xml", writer =>
            {
                writer.WriteStartElement("worksheet", Ns);
                writer.WriteStartElement("sheetViews", Ns); writer.WriteStartElement("sheetView", Ns); writer.WriteAttributeString("workbookViewId", "0");
                writer.WriteStartElement("pane", Ns); Attr(writer, ("ySplit", "1"), ("topLeftCell", "A2"), ("state", "frozen")); writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement();
                writer.WriteStartElement("cols", Ns);
                for (var column = 1; column <= sheet.Columns.Length; column++)
                { writer.WriteStartElement("col", Ns); Attr(writer, ("min", column.ToString()), ("max", column.ToString()), ("width", column == 2 ? "40" : "26"), ("customWidth", "1")); writer.WriteEndElement(); }
                writer.WriteEndElement(); writer.WriteStartElement("sheetData", Ns);
                var rowNumber = 0; Row(sheet.Columns.Cast<object?>().ToArray(), 1);
                foreach (var row in sheet.Rows) { token.ThrowIfCancellationRequested(); Row(row.Cells, row.Problem ? 2 : 0); }
                writer.WriteEndElement(); writer.WriteStartElement("autoFilter", Ns); writer.WriteAttributeString("ref", $"A1:{Column(sheet.Columns.Length - 1)}{rowNumber}"); writer.WriteEndElement(); writer.WriteEndElement();
                void Row(object?[] cells, int style)
                {
                    writer.WriteStartElement("row", Ns); writer.WriteAttributeString("r", (++rowNumber).ToString(CultureInfo.InvariantCulture));
                    for (var column = 0; column < cells.Length; column++)
                    {
                        var value = BmsInjectionReportData.Value(cells[column]);
                        if (value.Length > 32767) throw new InvalidDataException("REPORT_EXCEL_CELL_LIMIT");
                        writer.WriteStartElement("c", Ns); Attr(writer, ("r", Column(column) + rowNumber), ("s", style.ToString(CultureInfo.InvariantCulture)));
                        if (cells[column] is int or long or double or decimal && value.Count(char.IsDigit) <= 15)
                            writer.WriteElementString("v", Ns, value);
                        else
                        {
                            writer.WriteAttributeString("t", "inlineStr"); writer.WriteStartElement("is", Ns); writer.WriteStartElement("t", Ns);
                            writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve"); writer.WriteString(value); writer.WriteEndElement(); writer.WriteEndElement();
                        }
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
            });
        }
        Write("[Content_Types].xml", writer =>
        {
            const string content = "http://schemas.openxmlformats.org/package/2006/content-types";
            writer.WriteStartElement("Types", content);
            Element(writer, content, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
            Element(writer, content, "Default", ("Extension", "xml"), ("ContentType", "application/xml"));
            Element(writer, content, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"));
            Element(writer, content, "Override", ("PartName", "/xl/styles.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"));
            for (var index = 1; index <= sheets.Length; index++) Element(writer, content, "Override", ("PartName", $"/xl/worksheets/sheet{index}.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"));
            writer.WriteEndElement();
        });
        Write("xl/workbook.xml", writer =>
        {
            writer.WriteStartElement("workbook", Ns); writer.WriteStartElement("sheets", Ns);
            for (var index = 0; index < sheets.Length; index++)
            {
                writer.WriteStartElement("sheet", Ns); Attr(writer, ("name", sheets[index].Name), ("sheetId", (index + 1).ToString()));
                writer.WriteAttributeString("r", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships", "rId" + (index + 1)); writer.WriteEndElement();
            }
            writer.WriteEndElement(); writer.WriteEndElement();
        });
        Relationships("_rels/.rels", [("rId1", "officeDocument", "xl/workbook.xml")]);
        Relationships("xl/_rels/workbook.xml.rels", Enumerable.Range(1, sheets.Length).Select(index => ($"rId{index}", "worksheet", $"worksheets/sheet{index}.xml")).Append(("styles", "styles", "styles.xml")));
        Write("xl/styles.xml", writer => writer.WriteRaw(ProtocolReportWorkbook.Styles));

        void Relationships(string name, IEnumerable<(string Id, string Type, string Target)> values) => Write(name, writer =>
        {
            const string relations = "http://schemas.openxmlformats.org/package/2006/relationships";
            writer.WriteStartElement("Relationships", relations);
            foreach (var value in values) Element(writer, relations, "Relationship", ("Id", value.Id), ("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/" + value.Type), ("Target", value.Target));
            writer.WriteEndElement();
        });
        void Write(string name, Action<XmlWriter> content)
        {
            token.ThrowIfCancellationRequested();
            using var writer = XmlWriter.Create(archive.CreateEntry(name, CompressionLevel.Fastest).Open(), new() { Encoding = new UTF8Encoding(false), CloseOutput = true });
            content(writer);
        }
    }
    internal static void Pdf(string path, BmsInjectionReportData data, DateTimeOffset exportedAt, CancellationToken token)
    {
        using var pages = new ProtocolReportPdf.Pages(path, data.Name, data.RunId, "zh-CN", exportedAt, token);
        pages.Heading("注入测试工程报告", 22); pages.Text(data.Name, 16); pages.Text(data.Verdict, 20, data.Problem);
        pages.Text(BmsInjectionReportData.EvidenceNotice, 10);
        foreach (var table in data.Tables)
        {
            token.ThrowIfCancellationRequested(); if (table.Rows.Count == 0) continue;
            pages.Section(table.Name);
            for (var index = 0; index < table.Rows.Count; index++)
            {
                var row = table.Rows[index]; token.ThrowIfCancellationRequested();
                if (table.Name == "运行摘要") { pages.Field(BmsInjectionReportData.Value(row.Cells[0]), BmsInjectionReportData.Value(row.Cells[1]), row.Problem); continue; }
                pages.Heading($"{table.Name} / {index + 1}", 12);
                for (var column = 0; column < row.Cells.Length; column++)
                    if (row.Cells[column] is not null) pages.Field(table.Columns[column], BmsInjectionReportData.Value(row.Cells[column]), row.Problem);
            }
        }
        pages.Complete();
    }
    private static void Attr(XmlWriter writer, params (string Key, string Value)[] values)
    { foreach (var value in values) writer.WriteAttributeString(value.Key, value.Value); }
    private static void Element(XmlWriter writer, string ns, string name, params (string Key, string Value)[] values)
    { writer.WriteStartElement(name, ns); Attr(writer, values); writer.WriteEndElement(); }
    private static string Column(int index)
    { var result = ""; do { result = (char)('A' + index % 26) + result; index = index / 26 - 1; } while (index >= 0); return result; }
}
