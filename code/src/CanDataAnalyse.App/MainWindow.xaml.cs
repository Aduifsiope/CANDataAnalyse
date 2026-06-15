using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using Microsoft.Win32;

namespace CanDataAnalyse.App;

public partial class MainWindow : Window
{
    private readonly MainWorkspaceController _controller = new();
    private readonly CsvTemplateSerializer _templateSerializer = new();
    private readonly CsvTemplateLibrary _templateLibrary = new();
    private readonly IDbcParser _dbcParser = new DbcParserLibAdapter();
    private CancellationTokenSource? _generationCancellation;
    private bool _isGenerating;

    public MainWindow()
    {
        InitializeComponent();
        SignalTree.ItemsSource = _controller.VisibleMessages;
        ChartWorkspace.ExportAvailabilityChanged +=
            (_, _) => RefreshExportAvailability();
        Closing += (_, _) => _generationCancellation?.Cancel();
        RefreshExportAvailability();
    }

    private void OpenDbc_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 DBC 文件",
            Filter = "DBC 文件 (*.dbc)|*.dbc",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var result = _controller.LoadDatabase(
            dialog.FileName,
            _dbcParser.ParseFile(dialog.FileName));
        if (!result.IsSuccess)
        {
            ShowBlockingError("DBC 加载失败", result.ErrorMessage!);
            return;
        }

        RefreshSignalTree();
        DatabaseSummaryText.Text =
            $"{_controller.Messages.Count} 个报文 · " +
            $"{_controller.Messages.Sum(message => message.Signals.Count)} 个信号";
        DiagnosticSummaryText.Text = result.WarningCount == 0
            ? "DBC 加载完成。"
            : $"DBC 加载完成，包含 {result.WarningCount} 个警告。";
        RefreshFileStatus();
        ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var logDialog = new OpenFileDialog
        {
            Title = "选择 CAN 日志",
            Filter = "CAN 日志 (*.asc;*.csv)|*.asc;*.csv|ASC 日志 (*.asc)|*.asc|CSV 日志 (*.csv)|*.csv",
            CheckFileExists = true
        };
        if (logDialog.ShowDialog(this) != true)
        {
            return;
        }

        CsvTemplate? template = null;
        string? templatePath = null;
        if (Path.GetExtension(logDialog.FileName)
            .Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            if (!TrySelectTemplate(out template, out templatePath))
            {
                return;
            }
        }

        _controller.SetLog(logDialog.FileName, template, templatePath);
        ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
        GenerationProgressBar.Value = 0;
        ProgressDetailText.Text = "0%    0 行    0 B / 0 B";
        DiagnosticSummaryText.Text = "日志已选择，等待生成曲线。";
        RefreshFileStatus();
    }

    private void CsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        var editor = new CsvTemplateEditorWindow(_templateLibrary)
        {
            Owner = this
        };
        editor.ShowDialog();
        if (editor.LastSavedTemplatePath is null)
        {
            return;
        }

        try
        {
            var template = _templateSerializer.Load(editor.LastSavedTemplatePath);
            if (_controller.LogPath is not null &&
                Path.GetExtension(_controller.LogPath)
                    .Equals(".csv", StringComparison.OrdinalIgnoreCase))
            {
                _controller.SetLog(
                    _controller.LogPath,
                    template,
                    editor.LastSavedTemplatePath);
                ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
            }

            DiagnosticSummaryText.Text =
                $"当前 CSV 模板：{Path.GetFileName(editor.LastSavedTemplatePath)}";
            RefreshFileStatus();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowBlockingError("CSV 模板加载失败", exception.Message);
        }
    }

    private async void GenerateChart_Click(object sender, RoutedEventArgs e)
    {
        if (_generationCancellation is not null)
        {
            return;
        }

        _generationCancellation = new CancellationTokenSource();
        SetGeneratingState(true);
        GenerationProgressBar.Value = 0;
        DiagnosticSummaryText.Text = "正在解析日志并解码信号...";
        var progress = new Progress<LogParseProgress>(UpdateProgress);

        try
        {
            var cancellationToken = _generationCancellation.Token;
            var result = await Task.Run(
                () => _controller.GenerateAsync(progress, cancellationToken),
                CancellationToken.None);

            if (result.ParseSummary.Status == LogParseStatus.Canceled)
            {
                ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
                DiagnosticSummaryText.Text = "已取消。";
                GenerationProgressBar.Value = 0;
                return;
            }

            ProgressDetailText.Text = "生成曲线";
            ChartWorkspace.SetSources(result.Sources);
            GenerationProgressBar.Value = 100;
            ProgressDetailText.Text =
                $"100%    {result.ParseSummary.TotalLines:N0} 行";
            ShowGenerationSummary(result);
        }
        catch (InvalidOperationException exception)
        {
            ShowBlockingError("无法生成曲线", exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidDataException or DecoderFallbackException or
            NotSupportedException)
        {
            _controller.ClearGeneratedResult();
            ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
            GenerationProgressBar.Value = 0;
            DiagnosticSummaryText.Text = "曲线生成失败。";
            ShowBlockingError("曲线生成失败", exception.Message);
        }
        finally
        {
            _generationCancellation.Dispose();
            _generationCancellation = null;
            SetGeneratingState(false);
        }
    }

    private void CancelGeneration_Click(object sender, RoutedEventArgs e)
    {
        CancelGenerationButton.IsEnabled = false;
        DiagnosticSummaryText.Text = "正在取消...";
        _generationCancellation?.Cancel();
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (!ChartWorkspace.HasVisibleSeries)
        {
            ShowBlockingError("无法导出 PNG", "当前没有可导出的可见曲线。");
            RefreshExportAvailability();
            return;
        }

        var optionsWindow = new PngExportWindow(ChartWorkspace.PlotPixelSize)
        {
            Owner = this
        };
        if (optionsWindow.ShowDialog() != true ||
            optionsWindow.SelectedOptions is null)
        {
            return;
        }

        var defaults = PngExportFileDefaults.Create(
            _controller.LogPath,
            DateTimeOffset.Now);
        var dialog = new SaveFileDialog
        {
            Title = "导出曲线 PNG",
            Filter = "PNG 图片 (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaults.FileName
        };
        if (defaults.InitialDirectory is not null)
        {
            dialog.InitialDirectory = defaults.InitialDirectory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            ChartWorkspace.ExportPng(
                dialog.FileName,
                optionsWindow.SelectedOptions);
            DiagnosticSummaryText.Text =
                $"PNG 已导出：{dialog.FileName}";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or
            NotSupportedException)
        {
            ShowBlockingError("PNG 导出失败", exception.Message);
        }
    }

    private void SignalSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _controller.ApplySearch(SignalSearchBox.Text);
        RefreshSignalTree();
    }

    private void SignalSelection_Changed(object sender, RoutedEventArgs e) =>
        RefreshSelectionCount();

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _controller.ClearSelection();
        RefreshSignalTree();
        RefreshSelectionCount();
    }

    private void RefreshSignalTree()
    {
        SignalTree.ItemsSource = null;
        SignalTree.ItemsSource = _controller.VisibleMessages;
        RefreshSelectionCount();
    }

    private void RefreshSelectionCount() =>
        SelectedSignalCountText.Text = $"已选 {_controller.SelectedSignals.Count}";

    private void RefreshFileStatus()
    {
        var database = _controller.DatabasePath is null
            ? "尚未选择"
            : Path.GetFileName(_controller.DatabasePath);
        var log = _controller.LogPath is null
            ? "尚未选择"
            : Path.GetFileName(_controller.LogPath);
        var template = _controller.CsvTemplatePath is null
            ? "不适用"
            : Path.GetFileName(_controller.CsvTemplatePath);
        FileStatusText.Text =
            $"DBC: {database}    日志: {log}    模板: {template}";
    }

    private void UpdateProgress(LogParseProgress progress)
    {
        GenerationProgressBar.Value = progress.Percent;
        DiagnosticSummaryText.Text = progress.Stage;
        ProgressDetailText.Text =
            $"{progress.Percent:F1}%    {progress.ProcessedLines:N0} 行    " +
            $"{FormatBytes(progress.ProcessedBytes)} / {FormatBytes(progress.TotalBytes)}";
    }

    private void ShowGenerationSummary(WorkspaceGenerationResult result)
    {
        var parse = result.ParseSummary;
        var decoding = result.DecodingSummary;
        DiagnosticSummaryText.Text =
            $"数据帧 {parse.DataFrames:N0}    错误行 {parse.ErrorLines:N0}    " +
            $"跳过 {parse.IgnoredLines + parse.RemoteFrames:N0}    " +
            $"远程帧 {parse.RemoteFrames:N0}    错误帧 {parse.ErrorFrames:N0}    " +
            $"时间警告 {parse.TimestampRegressions:N0}    " +
            $"未知 ID {decoding.UnknownFrameCount:N0}    " +
            $"解码失败 {decoding.DecodeFailureCount:N0}    " +
            $"未出现信号 {decoding.MissingSignals.Count:N0}";
    }

    private void SetGeneratingState(bool isGenerating)
    {
        _isGenerating = isGenerating;
        OpenDbcButton.IsEnabled = !isGenerating;
        OpenLogButton.IsEnabled = !isGenerating;
        CsvTemplateButton.IsEnabled = !isGenerating;
        GenerateChartButton.IsEnabled = !isGenerating;
        CancelGenerationButton.IsEnabled = isGenerating;
        RefreshExportAvailability();
    }

    private void RefreshExportAvailability() =>
        ExportPngButton.IsEnabled =
            !_isGenerating && ChartWorkspace.HasVisibleSeries;

    private bool TrySelectTemplate(
        out CsvTemplate? template,
        out string? templatePath)
    {
        var dialog = new CsvTemplateSelectionWindow(_templateLibrary)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true ||
            dialog.SelectedTemplate is null ||
            dialog.SelectedTemplatePath is null)
        {
            template = null;
            templatePath = null;
            return false;
        }

        template = dialog.SelectedTemplate;
        templatePath = dialog.SelectedTemplatePath;
        return true;
    }

    private void ShowBlockingError(string title, string message) =>
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB"];
        var value = (double)bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:F1} {units[unitIndex]}";
    }
}
