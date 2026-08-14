using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.ChartDemo;

public partial class MainWindow : Window
{
    private bool _isLoaded;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        await LoadSelectedSampleAsync();
    }

    private async void SampleSourceSelector_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_isLoaded)
        {
            await LoadSelectedSampleAsync();
        }
    }

    private async Task LoadSelectedSampleAsync()
    {
        if (SampleSourceSelector.SelectedItem is not ComboBoxItem { Tag: string sampleKind })
        {
            return;
        }

        SampleSourceSelector.IsEnabled = false;
        LoadStatusText.Text = "正在加载...";
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (sampleKind == "performance")
            {
                var performanceSources = CreatePerformanceSources();
                ChartWorkspace.SetSources(performanceSources);
                ChartWorkspace.SetMode(ChartDisplayMode.Overlay);
                SampleSummaryText.Text =
                    "确定性百万点正弦曲线，每 200 秒包含一个尖峰，仅用于交互性能验收";
                LoadStatusText.Text =
                    $"{performanceSources.Sum(source => source.Series.Values.Count):N0} 个信号点";
                return;
            }

            if (sampleKind == "diagnostic")
            {
                var diagnosticSources = CreateDiagnosticSources();
                ChartWorkspace.SetSources(diagnosticSources);
                ChartWorkspace.SetMode(ChartDisplayMode.StackedSignals);
                SampleSummaryText.Text =
                    "包含一条正常曲线和一条时间倒退曲线；异常曲线不绘制并显示诊断";
                LoadStatusText.Text = "2 个信号 / 1 个预期诊断";
                return;
            }

            var result = await LoadFileSampleAsync(sampleKind);
            ChartWorkspace.SetSources(result.Sources);
            ChartWorkspace.SetMode(ChartDisplayMode.StackedSignals);
            var formatName = sampleKind.ToUpperInvariant();
            SampleSummaryText.Text =
                $"{formatName} → DBC 解码 → 3 条曲线；预期时间点：0、0.5、1、4、5 秒";
            LoadStatusText.Text =
                $"{result.ParseSummary.DataFrames} 帧 / " +
                $"{result.Sources.Sum(source => source.Series.Values.Count)} 个信号点";
        }
        catch (Exception exception)
        {
            SampleSummaryText.Text = "样例加载失败";
            LoadStatusText.Text = exception.Message;
        }
        finally
        {
            stopwatch.Stop();
            if (!LoadStatusText.Text.Contains("失败", StringComparison.Ordinal))
            {
                LoadStatusText.Text += $" / {stopwatch.Elapsed.TotalMilliseconds:F0} ms";
            }

            SampleSourceSelector.IsEnabled = true;
        }
    }

    private static async Task<ChartLogSeriesLoadResult> LoadFileSampleAsync(
        string sampleKind)
    {
        var sampleDirectory = FindRepositoryDirectory("assets", "chart-samples");
        var databaseResult = new DbcParserLibAdapter().ParseFile(
            Path.Combine(sampleDirectory, "chart-sample.dbc"));
        if (databaseResult.Diagnostics.Any(diagnostic =>
                diagnostic.Severity == DbcDiagnosticSeverity.Error))
        {
            throw new InvalidDataException("样例 DBC 解析失败。");
        }

        var database = databaseResult.Database;
        var selected = new[]
        {
            Select(database, "VehicleSpeed", "#2563EB"),
            Select(database, "CoolantTemperature", "#DC2626"),
            Select(database, "DriveState", "#16A34A")
        };
        var logPath = Path.Combine(
            sampleDirectory,
            sampleKind == "csv" ? "chart-sample.csv" : "chart-sample.asc");
        var template = sampleKind == "csv"
            ? new CsvTemplateSerializer().Load(
                Path.Combine(sampleDirectory, "chart-sample.cantemplate"))
            : null;

        return await new ChartLogSeriesLoader().LoadAsync(
            database,
            new LogParseRequest(logPath, template),
            selected);
    }

    private static SelectedSignal Select(
        CanDatabase database,
        string signalName,
        string color)
    {
        var message = database.Messages.Single(message => message.Id == 0x123);
        var signal = message.Signals.Single(signal => signal.Name == signalName);
        return new SelectedSignal(
            message.Id,
            message.Format,
            message.Name,
            signal.Name,
            signal.Unit,
            color,
            true);
    }

    private static IReadOnlyList<ChartSeriesSource> CreatePerformanceSources()
    {
        const int largePointCount = 1_000_000;
        var origin = new DateTimeOffset(2026, 8, 14, 9, 0, 0, TimeSpan.Zero)
            .ToUnixTimeMilliseconds() / 1000d;
        var largeTimes = new double[largePointCount];
        var largeValues = new double[largePointCount];
        for (var index = 0; index < largePointCount; index++)
        {
            var time = index * 0.01;
            largeTimes[index] = origin + time;
            largeValues[index] =
                72 +
                (4 * Math.Sin(time * 0.03)) +
                (index % 20_000 == 0 ? 10 : 0);
        }

        return new[]
        {
            Source("PerformanceWave", "%", "#2563EB", largeTimes, largeValues)
        };
    }

    private static IReadOnlyList<ChartSeriesSource> CreateDiagnosticSources() =>
        new[]
        {
            Source(
                "ValidSignal",
                "V",
                "#2563EB",
                AbsoluteTimes(0d, 1d, 2d),
                new[] { 10d, 11d, 12d }),
            Source(
                "DescendingTime",
                "A",
                "#DC2626",
                AbsoluteTimes(0d, 2d, 1d),
                new[] { 1d, 2d, 3d })
        };

    private static double[] AbsoluteTimes(params double[] offsets)
    {
        var origin = new DateTimeOffset(2026, 8, 14, 9, 0, 0, TimeSpan.Zero)
            .ToUnixTimeMilliseconds() / 1000d;
        return offsets.Select(offset => origin + offset).ToArray();
    }

    private static ChartSeriesSource Source(
        string signalName,
        string unit,
        string color,
        IEnumerable<double> timestamps,
        IEnumerable<double> values,
        IEnumerable<CanValueDescription>? valueDescriptions = null)
    {
        var selected = new SelectedSignal(
            0x100,
            CanFrameFormat.Standard,
            "DemoMessage",
            signalName,
            unit,
            color,
            true);

        return new ChartSeriesSource(
            new SignalTimeSeries(selected, timestamps, values),
            valueDescriptions);
    }

    private static string FindRepositoryDirectory(params string[] relativeSegments)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                new[] { current.FullName }.Concat(relativeSegments).ToArray());
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"找不到样例目录：{Path.Combine(relativeSegments)}");
    }
}
