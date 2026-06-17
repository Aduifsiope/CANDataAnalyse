using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

public partial class MainWindow : Window, IWorkspaceTemplateSelector, IWorkspaceReplacementPrompt
{
    private readonly MainWorkspaceController _controller = new();
    private readonly CsvTemplateSerializer _templateSerializer = new();
    private readonly CsvTemplateLibrary _templateLibrary = new();
    private readonly IDbcParser _dbcParser = new DbcParserLibAdapter();
    private readonly WorkspaceImportCoordinator _importCoordinator;
    private readonly CsvTemplateMatchService _csvTemplateMatchService;
    private CancellationTokenSource? _generationCancellation;
    private bool _isGenerating;
    private GridLength _expandedSignalPanelWidth = new(280);

    public MainWindow()
    {
        InitializeComponent();
        _importCoordinator = new WorkspaceImportCoordinator(
            _controller,
            _dbcParser,
            this,
            this);
        _csvTemplateMatchService = new CsvTemplateMatchService(_controller);
        _csvTemplateMatchService.MatchChanged += (_, result) =>
            Dispatcher.Invoke(() => RefreshCsvMatchStatus(result));

        SignalTree.ItemsSource = _controller.VisibleMessages;
        ChartWorkspace.ExportAvailabilityChanged +=
            (_, _) => RefreshExportAvailability();
        Closing += (_, _) =>
        {
            _generationCancellation?.Cancel();
            _csvTemplateMatchService.Dispose();
        };
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        RefreshExportAvailability();
    }

    private async void OpenDbc_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 DBC 文件",
            Filter = "DBC 文件 (*.dbc)|*.dbc",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ImportFilesAsync(new[] { dialog.FileName });
        }
    }

    private async void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 CAN 日志",
            Filter = "CAN 日志 (*.asc;*.csv)|*.asc;*.csv|ASC 日志 (*.asc)|*.asc|CSV 日志 (*.csv)|*.csv",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ImportFilesAsync(new[] { dialog.FileName });
        }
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
                StartCsvTemplateValidation();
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

            if (result.IsStale)
            {
                return;
            }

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

    private void SignalSelection_Changed(object sender, RoutedEventArgs e)
    {
        _controller.NotifySignalSelectionChanged();
        RefreshSignalTree();
        RefreshSelectionCount();
    }

    private void OnlySelectedSignals_Changed(object sender, RoutedEventArgs e)
    {
        _controller.SetShowOnlySelectedSignals(OnlySelectedSignalsCheckBox.IsChecked == true);
        RefreshSignalTree();
    }

    private void ClearSignalSearch_Click(object sender, RoutedEventArgs e)
    {
        SignalSearchBox.Clear();
        _controller.ApplySearch(string.Empty);
        RefreshSignalTree();
    }

    private void CollapseSignalPanel_Click(object sender, RoutedEventArgs e)
    {
        if (SignalPanelColumn.ActualWidth > 40)
        {
            _expandedSignalPanelWidth = SignalPanelColumn.Width;
        }

        _controller.SetSignalPanelCollapsed(true);
        SignalPanelContent.Visibility = Visibility.Collapsed;
        SignalPanelCollapsedRail.Visibility = Visibility.Visible;
        SignalPanelSplitter.Visibility = Visibility.Collapsed;
        SignalPanelColumn.Width = new GridLength(34);
    }

    private void ExpandSignalPanel_Click(object sender, RoutedEventArgs e)
    {
        _controller.SetSignalPanelCollapsed(false);
        SignalPanelCollapsedRail.Visibility = Visibility.Collapsed;
        SignalPanelContent.Visibility = Visibility.Visible;
        SignalPanelSplitter.Visibility = Visibility.Visible;
        SignalPanelColumn.Width = _expandedSignalPanelWidth;
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _controller.ClearSelection();
        RefreshSignalTree();
        RefreshSelectionCount();
    }

    private void ValidateCsvTemplate_Click(object sender, RoutedEventArgs e) =>
        StartCsvTemplateValidation();

    private void CancelCsvTemplateValidation_Click(object sender, RoutedEventArgs e) =>
        _csvTemplateMatchService.Cancel();

    private void ChangeCsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.LogPath is null ||
            !_controller.RequiresCsvTemplateMatch)
        {
            return;
        }

        if (!TrySelectTemplate(out var template, out var templatePath))
        {
            return;
        }

        _controller.SetLog(_controller.LogPath, template, templatePath);
        ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
        RefreshFileStatus();
        StartCsvTemplateValidation();
    }

    private async Task ImportFilesAsync(IEnumerable<string> filePaths)
    {
        if (_isGenerating)
        {
            DiagnosticSummaryText.Text = "正在生成曲线，暂不能导入文件。";
            return;
        }

        var result = await _importCoordinator.ImportAsync(filePaths);
        if (result.IsCanceled)
        {
            DiagnosticSummaryText.Text = result.ErrorMessage ?? "已取消。";
            return;
        }

        if (!result.IsSuccess)
        {
            ShowBlockingError("导入失败", result.ErrorMessage ?? "文件导入失败。");
            return;
        }

        RefreshSignalTree();
        DatabaseSummaryText.Text = _controller.Database is null
            ? "DBC 尚未加载"
            : $"{_controller.Messages.Count} 个报文 · " +
                $"{_controller.Messages.Sum(message => message.Signals.Count)} 个信号";
        ChartWorkspace.SetSources(Array.Empty<ChartSeriesSource>());
        GenerationProgressBar.Value = 0;
        ProgressDetailText.Text = "0%    0 行    0 B / 0 B";
        DiagnosticSummaryText.Text = result.WarningCount == 0
            ? "文件导入完成，等待生成曲线。"
            : $"文件导入完成，DBC 包含 {result.WarningCount} 个警告。";
        RefreshFileStatus();
        StartCsvTemplateValidation();
    }

    private void MainWindow_PreviewDragEnter(object sender, DragEventArgs e) =>
        UpdateDragOverlay(e);

    private void MainWindow_PreviewDragOver(object sender, DragEventArgs e) =>
        UpdateDragOverlay(e);

    private void MainWindow_PreviewDragLeave(object sender, DragEventArgs e) =>
        DragImportOverlay.Visibility = Visibility.Collapsed;

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        DragImportOverlay.Visibility = Visibility.Collapsed;
        if (_isGenerating)
        {
            return;
        }

        if (!TryGetDroppedFiles(e, out var files))
        {
            return;
        }

        await ImportFilesAsync(files);
    }

    private void UpdateDragOverlay(DragEventArgs e)
    {
        if (_isGenerating)
        {
            e.Effects = DragDropEffects.None;
            DragImportStatusText.Text = "正在生成曲线，暂不能导入文件";
            DragImportFileListText.Text = string.Empty;
            DragImportOverlay.Visibility = Visibility.Visible;
            e.Handled = true;
            return;
        }

        if (!TryGetDroppedFiles(e, out var files))
        {
            e.Effects = DragDropEffects.None;
            DragImportOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        var preflight = WorkspaceImportPreflight.Analyze(files);
        DragImportStatusText.Text = preflight.IsAccepted
            ? "释放以导入文件"
            : "无法导入这些文件";
        DragImportFileListText.Text = preflight.IsAccepted
            ? FormatDragImportFileList(preflight)
            : string.Join(Environment.NewLine, preflight.Errors);
        DragImportOverlay.Visibility = Visibility.Visible;
        e.Effects = preflight.IsAccepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static bool TryGetDroppedFiles(DragEventArgs e, out string[] files)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
        {
            files = droppedFiles;
            return true;
        }

        files = Array.Empty<string>();
        return false;
    }

    public bool TrySelectTemplate(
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

    public bool ConfirmReplacement(IReadOnlyList<string> replacementItems)
    {
        var message = "将替换当前已加载的文件：" +
            Environment.NewLine +
            string.Join(Environment.NewLine, replacementItems) +
            Environment.NewLine +
            "是否继续？";
        return MessageBox.Show(
            this,
            message,
            "确认替换",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private void StartCsvTemplateValidation()
    {
        if (!_controller.RequiresCsvTemplateMatch)
        {
            _csvTemplateMatchService.Cancel();
            _controller.ResetCsvTemplateMatch();
            RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
            return;
        }

        _csvTemplateMatchService.StartIfNeeded();
    }

    private void RefreshCsvMatchStatus(CsvTemplateMatchResult result)
    {
        CsvMatchStatusText.Foreground = result.Status == CsvTemplateMatchStatus.Failed
            ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
            : new SolidColorBrush(Color.FromRgb(100, 116, 139));
        CsvMatchStatusText.Text = result.Status switch
        {
            CsvTemplateMatchStatus.NotValidated => _controller.RequiresCsvTemplateMatch
                ? "CSV 模板匹配：未验证"
                : "CSV 模板匹配：不适用",
            CsvTemplateMatchStatus.Validating => "CSV 模板匹配：验证中...",
            CsvTemplateMatchStatus.Passed =>
                $"CSV 模板匹配：通过（{result.SuccessRate:P1}，{result.CandidateRows:N0} 行）",
            CsvTemplateMatchStatus.Failed =>
                $"CSV 模板匹配：失败（{result.SuccessRate:P1}，{FirstIssue(result)}）",
            CsvTemplateMatchStatus.Canceled => "CSV 模板匹配：已取消",
            _ => "CSV 模板匹配：未知"
        };

        if (result.Status == CsvTemplateMatchStatus.Validating)
        {
            CsvMatchStatusText.Text = "CSV 模板匹配：验证中... 0 / 1,000 行";
        }

        var requiresCsv = _controller.RequiresCsvTemplateMatch;
        ValidateCsvTemplateButton.IsEnabled = !_isGenerating && requiresCsv;
        CancelCsvTemplateValidationButton.IsEnabled =
            !_isGenerating && result.Status == CsvTemplateMatchStatus.Validating;
        ChangeCsvTemplateButton.IsEnabled = !_isGenerating && requiresCsv;
        EditCsvTemplateButton.IsEnabled = !_isGenerating && requiresCsv;
        CsvTemplateButton.IsEnabled = !_isGenerating;
        RefreshGenerateAvailability();
    }

    private static string FirstIssue(CsvTemplateMatchResult result) =>
        result.Issues.Count == 0
            ? "没有错误摘要"
            : $"{result.Issues[0].FieldName}: {result.Issues[0].Message}";

    private static string FormatDragImportFileList(WorkspaceImportPreflightResult result) =>
        string.Join(
            Environment.NewLine,
            result.Candidates.Select(candidate =>
                $"{FormatImportFileType(candidate.FileType)}：{candidate.DisplayName}"));

    private static string FormatImportFileType(WorkspaceImportFileType fileType) =>
        fileType switch
        {
            WorkspaceImportFileType.Database => "DBC",
            WorkspaceImportFileType.Log => "日志",
            _ => "不支持"
        };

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
        SignalPanelContent.IsEnabled = !isGenerating;
        SignalPanelCollapsedRail.IsEnabled = !isGenerating;
        CancelGenerationButton.IsEnabled = isGenerating;
        RefreshCsvMatchStatus(_controller.CsvTemplateMatch);
        RefreshExportAvailability();
    }

    private void RefreshGenerateAvailability()
    {
        GenerateChartButton.IsEnabled = !_isGenerating &&
            (!_controller.RequiresCsvTemplateMatch ||
                _controller.CsvTemplateMatch.Status == CsvTemplateMatchStatus.Passed);
    }

    private void RefreshExportAvailability() =>
        ExportPngButton.IsEnabled =
            !_isGenerating && ChartWorkspace.HasVisibleSeries;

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
