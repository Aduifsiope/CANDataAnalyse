using System.IO;
using System.Text;
using System.Windows;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.LogParsing;
using Microsoft.Win32;

namespace CanDataAnalyse.App;

public partial class MainWindow : Window
{
    private readonly CsvTemplateSerializer _templateSerializer = new();
    private string? _logPath;
    private string? _csvTemplatePath;
    private CsvTemplate? _csvTemplate;
    private CancellationTokenSource? _parseCancellation;

    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, _) => _parseCancellation?.Cancel();
    }

    private void CsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        var editor = new CsvTemplateEditorWindow
        {
            Owner = this
        };
        editor.ShowDialog();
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

        CsvTemplate? selectedTemplate = null;
        string? selectedTemplatePath = null;
        if (Path.GetExtension(logDialog.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var templateDialog = new OpenFileDialog
            {
                Title = "选择 CSV 模板",
                Filter = "CAN CSV 模板 (*.cantemplate.json)|*.cantemplate.json|JSON 文件 (*.json)|*.json",
                CheckFileExists = true,
                InitialDirectory = Path.GetDirectoryName(logDialog.FileName)
            };
            if (templateDialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                selectedTemplate = _templateSerializer.Load(templateDialog.FileName);
                selectedTemplatePath = templateDialog.FileName;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(
                    this,
                    exception.Message,
                    "CSV 模板加载失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }
        }

        _logPath = logDialog.FileName;
        _csvTemplate = selectedTemplate;
        _csvTemplatePath = selectedTemplatePath;
        ParseLogButton.IsEnabled = true;
        ParseProgressBar.Value = 0;
        DiagnosticSummaryText.Text = "数据帧: 0    错误行: 0    跳过: 0";
        ProgressDetailText.Text = "0%    0 行    0 B / 0 B";
        ParseStatusText.Text = "日志已选择，等待解析。";
        LogSelectionText.Text = selectedTemplatePath is null
            ? $"日志: {Path.GetFileName(_logPath)}"
            : $"日志: {Path.GetFileName(_logPath)}    模板: {Path.GetFileName(selectedTemplatePath)}";
    }

    private async void ParseLog_Click(object sender, RoutedEventArgs e)
    {
        if (_logPath is null || _parseCancellation is not null)
        {
            return;
        }

        _parseCancellation = new CancellationTokenSource();
        SetParsingState(isParsing: true);
        ParseStatusText.Text = "正在后台解析日志...";
        DiagnosticSummaryText.Text = "数据帧: 0    错误行: 0    跳过: 0";
        ParseProgressBar.Value = 0;
        var progress = new Progress<LogParseProgress>(UpdateProgress);

        try
        {
            var parser = LogFrameParserFactory.Create(_logPath);
            var request = new LogParseRequest(_logPath, _csvTemplate);
            var cancellationToken = _parseCancellation.Token;
            var summary = await Task.Run(
                () => parser.ParseAsync(
                    request,
                    (_, _) => ValueTask.CompletedTask,
                    progress,
                    cancellationToken),
                CancellationToken.None);

            ShowSummary(summary);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidDataException or DecoderFallbackException or NotSupportedException)
        {
            ParseProgressBar.Value = 0;
            ProgressDetailText.Text = "解析失败";
            ParseStatusText.Text = "日志解析失败。";
            MessageBox.Show(
                this,
                exception.Message,
                "日志解析失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _parseCancellation.Dispose();
            _parseCancellation = null;
            SetParsingState(isParsing: false);
        }
    }

    private void CancelParse_Click(object sender, RoutedEventArgs e)
    {
        if (_parseCancellation is null)
        {
            return;
        }

        CancelParseButton.IsEnabled = false;
        ParseStatusText.Text = "正在取消...";
        _parseCancellation.Cancel();
    }

    private void UpdateProgress(LogParseProgress progress)
    {
        ParseStatusText.Text = progress.Stage;
        ParseProgressBar.Value = progress.Percent;
        ProgressDetailText.Text =
            $"{progress.Percent:F1}%    {progress.ProcessedLines:N0} 行    " +
            $"{FormatBytes(progress.ProcessedBytes)} / {FormatBytes(progress.TotalBytes)}";
    }

    private void ShowSummary(LogParseSummary summary)
    {
        var skipped = summary.IgnoredLines + summary.RemoteFrames;
        DiagnosticSummaryText.Text =
            $"数据帧: {summary.DataFrames:N0}    错误行: {summary.ErrorLines:N0}    " +
            $"跳过: {skipped:N0}    远程帧: {summary.RemoteFrames:N0}    " +
            $"错误帧: {summary.ErrorFrames:N0}    时间警告: {summary.TimestampRegressions:N0}    " +
            $"格式推断: {summary.InferredFrameFormats:N0}";

        if (summary.Status == LogParseStatus.Canceled)
        {
            ParseStatusText.Text = "已取消。";
            return;
        }

        ParseStatusText.Text = summary.IsPossiblyOutOfOrder
            ? "解析完成，日志时间可能乱序。"
            : "解析完成。";
    }

    private void SetParsingState(bool isParsing)
    {
        OpenLogButton.IsEnabled = !isParsing;
        ParseLogButton.IsEnabled = !isParsing && _logPath is not null;
        CancelParseButton.IsEnabled = isParsing;
    }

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
