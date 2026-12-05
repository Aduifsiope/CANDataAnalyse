using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
public sealed class CanFdLocalWorkflowTests
{
    private const long ExpectedCanFdFrames = 474_509;

    [Test]
    [Explicit]
    [Category("M21ALocal")]
    public async Task MainWindowImportsGeneratesAndExportsMandatoryCanFdSample()
    {
        var sampleRoot = FindSampleRoot();
        var dbcPath = Path.Combine(sampleRoot, "CANFD_TEST_DBC.dbc");
        var ascPath = Path.Combine(sampleRoot, "CANFD_TEST_FILE.asc");
        var excelPath = TemporaryPath("xlsx");
        var pngPath = TemporaryPath("png");
        var window = new MainWindow();

        try
        {
            await ImportWithMainWindowAsync(window, dbcPath, ascPath);
            var controller = GetField<MainWorkspaceController>(window, "_controller");
            SelectSignal(controller, 0x5140, "VCDM_VehPitchAg");
            SelectSignal(controller, 0x4140, "VCDM_41_Chks");
            controller.NotifySignalSelectionChanged();

            var generationTimer = Stopwatch.StartNew();
            var result = await controller.GenerateAsync();
            generationTimer.Stop();

            var chart = GetField<ChartWorkspaceControl>(window, "ChartWorkspace");
            InitializeChart(chart);
            chart.SetSources(result.Sources);

            var pngTimer = Stopwatch.StartNew();
            chart.ExportPng(pngPath, new PngExportOptions(1_280, 720));
            pngTimer.Stop();

            var excelTimer = Stopwatch.StartNew();
            new ExcelDataExporter().Export(excelPath, result.Sources);
            excelTimer.Stop();

            var process = Process.GetCurrentProcess();
            process.Refresh();
            TestContext.Progress.WriteLine(
                $"M21A app workflow: generation {generationTimer.Elapsed}; " +
                $"PNG {pngTimer.Elapsed}; Excel {excelTimer.Elapsed}; " +
                $"peak working set {process.PeakWorkingSet64 / 1024d / 1024d:F1} MiB");

            using var excel = ZipFile.OpenRead(excelPath);
            var sheetPrefix = ReadEntryPrefix(
                excel,
                "xl/worksheets/sheet1.xml",
                8_192);
            var png = ReadPng(pngPath);

            Assert.Multiple(() =>
            {
                Assert.That(controller.DatabasePath, Is.EqualTo(dbcPath));
                Assert.That(controller.LogPath, Is.EqualTo(ascPath));
                Assert.That(controller.SelectedSignals.Select(signal => signal.SignalName),
                    Is.EquivalentTo(new[] { "VCDM_VehPitchAg", "VCDM_41_Chks" }));
                Assert.That(result.IsStale, Is.False);
                Assert.That(result.ParseSummary.Status, Is.EqualTo(LogParseStatus.Completed));
                Assert.That(result.ParseSummary.CanFdDataFrames,
                    Is.EqualTo(ExpectedCanFdFrames));
                Assert.That(result.ParseSummary.ErrorLines, Is.EqualTo(0));
                Assert.That(result.DecodingSummary.ProtocolMismatchFrameCount,
                    Is.EqualTo(0));
                Assert.That(result.Sources, Has.Count.EqualTo(2));
                Assert.That(result.Sources.All(source => source.Series.Values.Count > 0),
                    Is.True);
                Assert.That(chart.HasVisibleSeries, Is.True);
                Assert.That(new FileInfo(excelPath).Length, Is.GreaterThan(0));
                Assert.That(sheetPrefix,
                    Does.Contain("VCDM_VehPitchAg").And.Contain("VCDM_41_Chks"));
                Assert.That(new FileInfo(pngPath).Length, Is.GreaterThan(0));
                Assert.That(png.PixelWidth, Is.EqualTo(1_280));
                Assert.That(png.PixelHeight, Is.EqualTo(720));
                Assert.That(process.PeakWorkingSet64, Is.GreaterThan(0));
            });
        }
        finally
        {
            window.Close();
            File.Delete(excelPath);
            File.Delete(pngPath);
        }
    }

    private static async Task ImportWithMainWindowAsync(
        MainWindow window,
        string dbcPath,
        string ascPath)
    {
        var method = typeof(AnalysisWorkspaceControl).GetMethod(
            "ImportFromFileButtonAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(MainWindow), "ImportFromFileButtonAsync");
        var task = (Task?)method.Invoke(
            window.AnalysisWorkspace,
            new object[] { new[] { dbcPath, ascPath } });
        await (task ?? throw new InvalidOperationException("Import did not return a task."));
    }

    private static void SelectSignal(
        MainWorkspaceController controller,
        uint messageId,
        string signalName)
    {
        var message = controller.Messages.Single(candidate =>
            candidate.Definition.Id == messageId &&
            candidate.Definition.Format == CanFrameFormat.Extended);
        message.Signals.Single(candidate =>
            candidate.Name == signalName).IsSelected = true;
    }

    private static void InitializeChart(ChartWorkspaceControl chart)
    {
        var method = typeof(ChartWorkspaceControl).GetMethod(
            "ChartWorkspaceControl_Loaded",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(
                nameof(ChartWorkspaceControl),
                "ChartWorkspaceControl_Loaded");
        method.Invoke(chart, new object[] { chart, new RoutedEventArgs() });
    }

    private static T GetField<T>(object target, string fieldName) where T : class
    {
        if (target is MainWindow main) target = main.AnalysisWorkspace;
        return (T)(target.GetType().GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(target)
            ?? throw new MissingFieldException(target.GetType().Name, fieldName));
    }

    private static BitmapFrame ReadPng(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    private static string ReadEntryPrefix(
        ZipArchive archive,
        string entryName,
        int maximumCharacters)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new InvalidOperationException($"Missing entry: {entryName}");
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var buffer = new char[maximumCharacters];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, count);
    }

    private static string FindSampleRoot()
    {
        var current = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "assets", "canfd-samples");
            if (File.Exists(Path.Combine(candidate, "CANFD_TEST_FILE.asc")) &&
                File.Exists(Path.Combine(candidate, "CANFD_TEST_DBC.dbc")))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("找不到 M21A CAN FD 本地回归样本。");
    }

    private static string TemporaryPath(string extension) =>
        Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"CanDataAnalyse-M21A-{Guid.NewGuid():N}.{extension}");
}
