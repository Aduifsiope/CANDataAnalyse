using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Exporting;

public sealed class ExcelDataExporter
{
    public const int ExcelSingleSheetRowLimit = 1_048_576;
    public const int ExcelMaximumDataColumns = 16_383;
    private const double MaximumHoldSeconds = 2d;
    private const double MaximumPerSecondCarrySeconds = 3d;
    private readonly int _maxSheetRows;
    private readonly ILocalizationService? _localization;

    public ExcelDataExporter(
        int maxSheetRows = ExcelSingleSheetRowLimit,
        ILocalizationService? localization = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSheetRows);
        _maxSheetRows = maxSheetRows;
        _localization = localization ??
            (LocalizationRuntime.IsInitialized ? LocalizationRuntime.Current : null);
    }

    public void Export(string path, IEnumerable<ChartSeriesSource> sources)
        => Export(path, sources, ExcelExportOptions.Default);

    public void Export(
        string path,
        IEnumerable<ChartSeriesSource> sources,
        ExcelExportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(options);

        var exportSources = sources
            .Where(source =>
                source.ValidationDiagnostic is null ||
                source.ValidationDiagnostic.Code == ChartSeriesDiagnosticCode.EmptySeries)
            .ToArray();
        if (exportSources.Length == 0)
        {
            throw new InvalidOperationException(
                T("Excel.NoData", "没有可导出的曲线数据。"));
        }

        if (exportSources.Length > ExcelMaximumDataColumns)
        {
            throw new InvalidOperationException(
                T(
                    "Excel.ColumnLimit",
                    "导出信号数量超过 Excel 单 Sheet 列数上限，请减少信号数量后重试。"));
        }

        var timeline = BuildTimeline(exportSources, options.Mode);
        if (timeline.Count == 0)
        {
            throw new InvalidOperationException(
                T("Excel.NoData", "没有可导出的曲线数据。"));
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        path = Path.GetFullPath(path);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "[Content_Types].xml", ContentTypesXml());
                WriteEntry(archive, "_rels/.rels", RootRelationshipsXml());
                WriteEntry(archive, "xl/workbook.xml", WorkbookXml());
                WriteEntry(archive, "xl/_rels/workbook.xml.rels", WorkbookRelationshipsXml());
                WriteEntry(archive, "xl/styles.xml", StylesXml());
                WriteEntry(
                    archive,
                    "xl/worksheets/sheet1.xml",
                    writer => WriteDataSheetXml(writer, exportSources, timeline, options.Mode));
                WriteEntry(
                    archive,
                    "xl/worksheets/sheet2.xml",
                    writer => WriteDescriptionSheetXml(writer, exportSources));
            }
            if (File.Exists(path))
            {
                File.Replace(temporaryPath, path, null);
            }
            else
            {
                File.Move(temporaryPath, path);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private IReadOnlyList<double> BuildTimeline(
        IReadOnlyList<ChartSeriesSource> sources,
        ExcelExportMode mode) => mode switch
        {
            ExcelExportMode.SampleTimeline => BuildSampleTimeline(sources),
            ExcelExportMode.PerSecondSummary => BuildPerSecondTimeline(sources),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };

    private IReadOnlyList<double> BuildSampleTimeline(
        IReadOnlyList<ChartSeriesSource> sources)
    {
        var timeline = new SortedSet<double>();
        foreach (var source in sources)
        {
            foreach (var timestamp in source.Series.Timestamps)
            {
                if (double.IsFinite(timestamp))
                {
                    if (timeline.Add(timestamp) && timeline.Count + 2 > _maxSheetRows)
                    {
                        throw new InvalidOperationException(
                            T(
                                "Excel.RowLimit",
                                "导出行数超过 Excel 单 Sheet 行数上限，请减少信号数量或时间点后重试。"));
                    }
                }
            }
        }

        return timeline.ToArray();
    }

    private IReadOnlyList<double> BuildPerSecondTimeline(
        IReadOnlyList<ChartSeriesSource> sources)
    {
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        foreach (var source in sources)
        {
            foreach (var timestamp in source.Series.Timestamps)
            {
                if (!double.IsFinite(timestamp))
                {
                    continue;
                }

                minimum = Math.Min(minimum, timestamp);
                maximum = Math.Max(maximum, timestamp);
            }
        }

        if (!double.IsFinite(minimum) || !double.IsFinite(maximum))
        {
            return Array.Empty<double>();
        }

        var firstSecond = Math.Ceiling(minimum);
        var lastSecond = Math.Ceiling(maximum);
        var rowCount = lastSecond - firstSecond + 1d;
        if (rowCount > _maxSheetRows - 2d)
        {
            throw new InvalidOperationException(
                T(
                    "Excel.RowLimit",
                    "导出行数超过 Excel 单 Sheet 行数上限，请减少信号数量或时间点后重试。"));
        }

        var timeline = new double[checked((int)rowCount)];
        for (var index = 0; index < timeline.Length; index++)
        {
            timeline[index] = firstSecond + index;
        }

        return timeline;
    }

    private void WriteDataSheetXml(
        TextWriter writer,
        IReadOnlyList<ChartSeriesSource> sources,
        IReadOnlyList<double> timeline,
        ExcelExportMode mode)
    {
        writer.Write(XmlHeader());
        writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        writer.Write("<row r=\"1\">");
        AppendInlineStringCell(writer, "A1", GetLegend(mode));
        writer.Write("</row>");
        writer.Write("<row r=\"2\">");
        AppendInlineStringCell(writer, "A2", T("Excel.Time", "时间"));
        for (var sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
        {
            AppendInlineStringCell(
                writer,
                CellReference(sourceIndex + 2, 2),
                sources[sourceIndex].Series.Signal.SignalName);
        }

        writer.Write("</row>");

        for (var rowIndex = 0; rowIndex < timeline.Count; rowIndex++)
        {
            var excelRow = rowIndex + 3;
            var timestamp = timeline[rowIndex];
            writer.Write(string.Create(
                CultureInfo.InvariantCulture,
                $"<row r=\"{excelRow}\">"));
            AppendNumberCell(
                writer,
                CellReference(1, excelRow),
                DateTimeOffset.UnixEpoch
                    .AddSeconds(timestamp)
                    .ToLocalTime()
                    .DateTime
                    .ToOADate(),
                3);

            for (var sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
            {
                var source = sources[sourceIndex];
                var value = GetExportValue(
                    source,
                    timestamp,
                    mode == ExcelExportMode.PerSecondSummary
                        ? MaximumPerSecondCarrySeconds
                        : MaximumHoldSeconds);
                if (value is null)
                {
                    continue;
                }

                AppendNumberCell(
                    writer,
                    CellReference(sourceIndex + 2, excelRow),
                    value.Value.Value,
                    value.Value.IsRealSample ? 1 : 2);
            }

            writer.Write("</row>");
        }

        writer.Write("</sheetData></worksheet>");
    }

    private void WriteDescriptionSheetXml(
        TextWriter writer,
        IReadOnlyList<ChartSeriesSource> sources)
    {
        writer.Write(XmlHeader());
        writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        writer.Write("<row r=\"1\">");
        AppendInlineStringCell(writer, "A1", T("Excel.MessageName", "报文名"));
        AppendInlineStringCell(writer, "B1", "CAN ID");
        AppendInlineStringCell(writer, "C1", T("Excel.FrameFormat", "帧格式"));
        AppendInlineStringCell(writer, "D1", T("Excel.SignalName", "信号名"));
        AppendInlineStringCell(writer, "E1", T("Excel.Unit", "单位"));
        writer.Write("</row>");

        for (var index = 0; index < sources.Count; index++)
        {
            var row = index + 2;
            var signal = sources[index].Series.Signal;
            writer.Write(string.Create(
                CultureInfo.InvariantCulture,
                $"<row r=\"{row}\">"));
            AppendInlineStringCell(writer, CellReference(1, row), signal.MessageName);
            AppendInlineStringCell(
                writer,
                CellReference(2, row),
                string.Create(CultureInfo.InvariantCulture, $"0x{signal.MessageId:X}"));
            AppendInlineStringCell(writer, CellReference(3, row), FormatFrame(signal.MessageFormat));
            AppendInlineStringCell(writer, CellReference(4, row), signal.SignalName);
            AppendInlineStringCell(writer, CellReference(5, row), signal.Unit);
            writer.Write("</row>");
        }

        writer.Write("</sheetData></worksheet>");
    }

    private static ExportCellValue? GetExportValue(
        ChartSeriesSource source,
        double timestamp,
        double maximumHoldSeconds)
    {
        var timestamps = source.Series.Timestamps;
        var values = source.Series.Values;
        var upper = UpperBound(timestamps, timestamp);
        if (upper <= 0)
        {
            return null;
        }

        var sampleIndex = upper - 1;
        var sampleTime = timestamps[sampleIndex];
        var isRealSample = sampleTime.Equals(timestamp);
        if (!isRealSample && timestamp - sampleTime > maximumHoldSeconds)
        {
            return null;
        }

        return new ExportCellValue(values[sampleIndex], isRealSample);
    }

    private string GetLegend(ExcelExportMode mode) => mode switch
    {
        ExcelExportMode.SampleTimeline => T(
            "Excel.Legend",
            "颜色说明：浅绿色=真实采样点；浅灰色=插值点；空白=无可用值"),
        ExcelExportMode.PerSecondSummary => T(
            "Excel.Legend.PerSecond",
            "颜色说明：浅绿色=该秒真实采样点；浅灰色=3 秒内历史值；空白=无可用值"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    private static int UpperBound(IReadOnlyList<double> values, double target)
    {
        var low = 0;
        var high = values.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (values[middle] <= target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static void AppendInlineStringCell(
        TextWriter writer,
        string reference,
        string value)
    {
        writer.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>"));
        writer.Write(EscapeXml(value));
        writer.Write("</t></is></c>");
    }

    private static void AppendNumberCell(
        TextWriter writer,
        string reference,
        double value,
        int styleIndex)
    {
        writer.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"<c r=\"{reference}\" s=\"{styleIndex}\"><v>{value.ToString("G17", CultureInfo.InvariantCulture)}</v></c>"));
    }

    private static string CellReference(int column, int row) =>
        $"{ColumnName(column)}{row}";

    private static string ColumnName(int column)
    {
        var name = string.Empty;
        while (column > 0)
        {
            column--;
            name = (char)('A' + column % 26) + name;
            column /= 26;
        }

        return name;
    }

    private static string FormatFrame(CanFrameFormat format) =>
        format == CanFrameFormat.Extended ? "Extended" : "Standard";

    private static string EscapeXml(string? value) =>
        (value ?? string.Empty)
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);

    private static void WriteEntry(
        ZipArchive archive,
        string name,
        string content)
        => WriteEntry(archive, name, writer => writer.Write(content));

    private static void WriteEntry(
        ZipArchive archive,
        string name,
        Action<TextWriter> writeContent)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new StreamWriter(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writeContent(writer);
    }

    private static string XmlHeader() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";

    private static string ContentTypesXml() =>
        XmlHeader() +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
        "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
        "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
        "</Types>";

    private static string RootRelationshipsXml() =>
        XmlHeader() +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private string WorkbookXml() =>
        XmlHeader() +
        "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
        "<sheets>" +
        $"<sheet name=\"{EscapeXml(T("Excel.Sheet.Data", "曲线数据"))}\" sheetId=\"1\" r:id=\"rId1\"/>" +
        $"<sheet name=\"{EscapeXml(T("Excel.Sheet.Info", "信号说明"))}\" sheetId=\"2\" r:id=\"rId2\"/>" +
        "</sheets>" +
        "</workbook>";

    private string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback, _localization);

    private static string WorkbookRelationshipsXml() =>
        XmlHeader() +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>" +
        "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
        "</Relationships>";

    private static string StylesXml() =>
        XmlHeader() +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"yyyy-mm-dd hh:mm:ss.000\"/></numFmts>" +
        "<fonts count=\"1\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
        "<fills count=\"4\">" +
        "<fill><patternFill patternType=\"none\"/></fill>" +
        "<fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDCFCE7\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFF1F5F9\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "</fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"4\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFill=\"1\"/>" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"3\" borderId=\"0\" xfId=\"0\" applyFill=\"1\"/>" +
        "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";

    private readonly record struct ExportCellValue(double Value, bool IsRealSample);
}
