using System.IO.Compression;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.App.Tests.Exporting;

public sealed class ExcelDataExportTests
{
    [Test]
    public void ExportRejectsMoreSignalsThanExcelHasColumns()
    {
        var exporter = new ExcelDataExporter();
        var sources = Enumerable.Range(0, ExcelDataExporter.ExcelMaximumDataColumns + 1)
            .Select(index => Source(
                $"Signal{index}",
                string.Empty,
                new[] { 0d },
                new[] { (double)index },
                messageId: (uint)(0x100 + index)))
            .ToArray();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            exporter.Export(TemporaryXlsxPath(), sources));

        Assert.That(exception!.Message, Does.Contain("Excel"));
    }

    [Test]
    public void ExportWritesUnionTimelineWithRealAndInterpolatedCells()
    {
        var exporter = new ExcelDataExporter();
        var path = TemporaryXlsxPath();
        try
        {
            exporter.Export(
                path,
                new[]
                {
                    Source(
                        "Voltage",
                        "V",
                        new[] { 0d, 3d, 3.001d },
                        new[] { 10d, 30d, 31d }),
                    Source(
                        "Current",
                        "A",
                        new[] { 1d },
                        new[] { 5d },
                        messageId: 0x200,
                        messageName: "CurrentMessage")
                });

            using var archive = ZipFile.OpenRead(path);
            var dataSheet = ReadEntry(archive, "xl/worksheets/sheet1.xml");
            var styles = ReadEntry(archive, "xl/styles.xml");

            Assert.Multiple(() =>
            {
                Assert.That(ReadEntry(archive, "xl/workbook.xml"), Does.Contain("曲线数据"));
                Assert.That(ReadEntry(archive, "xl/workbook.xml"), Does.Contain("信号说明"));
                Assert.That(dataSheet, Does.Contain("颜色说明：浅绿色=真实采样点；浅灰色=插值点；空白=无可用值"));
                Assert.That(dataSheet, Does.Contain("<c r=\"A3\" s=\"3\"><v>"));
                Assert.That(dataSheet, Does.Contain("<c r=\"A4\" s=\"3\"><v>"));
                Assert.That(dataSheet, Does.Contain("<c r=\"A5\" s=\"3\"><v>"));
                Assert.That(dataSheet, Does.Contain("<c r=\"B3\" s=\"1\"><v>10</v></c>"));
                Assert.That(dataSheet, Does.Contain("<c r=\"B4\" s=\"2\"><v>10</v></c>"));
                Assert.That(dataSheet, Does.Contain("<c r=\"C4\" s=\"1\"><v>5</v></c>"));
                Assert.That(dataSheet, Does.Contain("<c r=\"C5\" s=\"2\"><v>5</v></c>"));
                Assert.That(dataSheet, Does.Not.Contain("C6"));
                Assert.That(styles, Does.Contain("FFDCFCE7"));
                Assert.That(styles, Does.Contain("FFF1F5F9"));
                Assert.That(styles, Does.Contain("yyyy-mm-dd hh:mm:ss.000"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ExportWritesSignalDescriptionSheet()
    {
        var exporter = new ExcelDataExporter();
        var path = TemporaryXlsxPath();
        try
        {
            exporter.Export(
                path,
                new[]
                {
                    Source(
                        "Speed",
                        "km/h",
                        new[] { 86_400.123d },
                        new[] { 88.8d },
                        messageId: 0x18FEF100,
                        messageFormat: CanFrameFormat.Extended,
                        messageName: "VehicleSpeed")
                });

            using var archive = ZipFile.OpenRead(path);
            var dataSheet = ReadEntry(archive, "xl/worksheets/sheet1.xml");
            var descriptionSheet = ReadEntry(archive, "xl/worksheets/sheet2.xml");

            Assert.Multiple(() =>
            {
                Assert.That(dataSheet, Does.Contain("<c r=\"A3\" s=\"3\"><v>"));
                Assert.That(descriptionSheet, Does.Contain("VehicleSpeed"));
                Assert.That(descriptionSheet, Does.Contain("0x18FEF100"));
                Assert.That(descriptionSheet, Does.Contain("Extended"));
                Assert.That(descriptionSheet, Does.Contain("Speed"));
                Assert.That(descriptionSheet, Does.Contain("km/h"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ExportKeepsSelectedSignalColumnsWhenSeriesIsEmpty()
    {
        var exporter = new ExcelDataExporter();
        var path = TemporaryXlsxPath();
        try
        {
            exporter.Export(
                path,
                new[]
                {
                    Source(
                        "Voltage",
                        "V",
                        new[] { 0d },
                        new[] { 10d }),
                    Source(
                        "MissingSignal",
                        "%",
                        Array.Empty<double>(),
                        Array.Empty<double>(),
                        messageId: 0x200,
                        messageName: "MissingMessage")
                });

            using var archive = ZipFile.OpenRead(path);
            var dataSheet = ReadEntry(archive, "xl/worksheets/sheet1.xml");
            var descriptionSheet = ReadEntry(archive, "xl/worksheets/sheet2.xml");

            Assert.Multiple(() =>
            {
                Assert.That(dataSheet, Does.Contain("MissingSignal"));
                Assert.That(dataSheet, Does.Not.Contain("C3"));
                Assert.That(descriptionSheet, Does.Contain("MissingMessage"));
                Assert.That(descriptionSheet, Does.Contain("MissingSignal"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ExportRejectsRowsBeyondSingleSheetLimit()
    {
        var exporter = new ExcelDataExporter(maxSheetRows: 3);
        var path = TemporaryXlsxPath();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            exporter.Export(
                path,
                new[]
                {
                    Source(
                        "Voltage",
                        "V",
                        new[] { 0d, 1d, 2d },
                        new[] { 10d, 11d, 12d })
                }));

        Assert.That(exception!.Message, Does.Contain("Excel 单 Sheet 行数上限"));
    }

    [Test]
    public void ExportRejectsEmptySources()
    {
        var exporter = new ExcelDataExporter();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            exporter.Export(TemporaryXlsxPath(), Array.Empty<ChartSeriesSource>()));

        Assert.That(exception!.Message, Does.Contain("没有可导出的曲线数据"));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ExportUsesEnglishWorkbookLabelsWhenEnglishIsSelected()
    {
        var localization = new LocalizationService(
            new ResourceDictionary(),
            AppLanguage.English,
            _ =>
            {
                var dictionary = new ResourceDictionary();
                foreach (var key in LocalizationKeys.All)
                {
                    dictionary[key] = key;
                }

                dictionary["Excel.Legend"] =
                    "Color legend: light green = real samples; light gray = interpolated values; blank = unavailable";
                dictionary["Excel.Time"] = "Time";
                dictionary["Excel.MessageName"] = "Message Name";
                dictionary["Excel.FrameFormat"] = "Frame Format";
                dictionary["Excel.SignalName"] = "Signal Name";
                dictionary["Excel.Unit"] = "Unit";
                dictionary["Excel.Sheet.Data"] = "Curve Data";
                dictionary["Excel.Sheet.Info"] = "Signal Info";
                return dictionary;
            });
        var exporter = new ExcelDataExporter(localization: localization);
        var path = TemporaryXlsxPath();
        try
        {
            exporter.Export(
                path,
                new[]
                {
                    Source(
                        "Voltage",
                        "V",
                        new[] { 0d },
                        new[] { 10d })
                });

            using var archive = ZipFile.OpenRead(path);
            Assert.Multiple(() =>
            {
                Assert.That(
                    ReadEntry(archive, "xl/workbook.xml"),
                    Does.Contain("Curve Data").And.Contain("Signal Info"));
                Assert.That(
                    ReadEntry(archive, "xl/worksheets/sheet1.xml"),
                    Does.Contain("Color legend:").And.Contain("Time"));
                Assert.That(
                    ReadEntry(archive, "xl/worksheets/sheet2.xml"),
                    Does.Contain("Message Name").And.Contain("Signal Name"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static ChartSeriesSource Source(
        string signalName,
        string unit,
        IEnumerable<double> timestamps,
        IEnumerable<double> values,
        uint messageId = 0x100,
        CanFrameFormat messageFormat = CanFrameFormat.Standard,
        string messageName = "Message")
    {
        var selectedSignal = new SelectedSignal(
            messageId,
            messageFormat,
            messageName,
            signalName,
            unit,
            "#2563EB",
            true);
        return new ChartSeriesSource(new SignalTimeSeries(
            selectedSignal,
            timestamps,
            values));
    }

    private static string ReadEntry(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new InvalidOperationException($"Missing entry: {entryName}");
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string TemporaryXlsxPath() =>
        Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"CanDataAnalyse-{Guid.NewGuid():N}.xlsx");
}
