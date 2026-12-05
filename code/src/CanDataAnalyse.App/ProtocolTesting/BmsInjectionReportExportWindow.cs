using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionReportExportWindow : Window, IAsyncDisposable
{
    internal string ResultDirectory { get; }
    internal CheckBox ExcelBox { get; } = new() { Content = "Excel 工程表格", Margin = new(0, 0, 18, 0) };
    internal CheckBox PdfBox { get; } = new() { Content = "PDF 评审报告" };
    internal TextBox ParentBox { get; } = ProtocolTestUi.Box();
    internal TextBox NameBox { get; } = ProtocolTestUi.Box();
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
    internal Button ExportButton { get; } = ProtocolTestUi.Button("Report.Export", ButtonIcon.Download);
    internal ProtocolReportResult? Result { get; private set; }
    private readonly StackPanel options = new();
    private readonly Button close = ProtocolTestUi.Button("Common.Close", ButtonIcon.Cancel);
    private readonly TextBlock preview = new() { TextWrapping = TextWrapping.Wrap, Foreground = TextPresentation.MutedBrush };
    private readonly ProgressBar progress = new() { Height = 6, IsIndeterminate = true, Visibility = Visibility.Collapsed, Margin = new(0, 8, 0, 8) };
    private CancellationTokenSource? cancellation;
    private Task? operation;
    private bool closed, closing;

    internal BmsInjectionReportExportWindow(string resultDirectory)
    {
        ResultDirectory = Path.GetFullPath(resultDirectory);
        Title = "导出注入测试报告"; Width = 680; Height = 460; MinWidth = 440; MinHeight = 360;
        Background = Brushes.White; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ProtocolTestUi.AttachFallback(this);
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        var root = new DockPanel { Margin = new(18) }; Content = root;
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        commands.Children.Add(close); commands.Children.Add(ExportButton); DockPanel.SetDock(commands, Dock.Bottom); root.Children.Add(commands);
        DockPanel.SetDock(Status, Dock.Bottom); root.Children.Add(Status); DockPanel.SetDock(progress, Dock.Bottom); root.Children.Add(progress);
        root.Children.Add(new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        options.Children.Add(new TextBlock { Text = "注入测试工程报告", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 12) });
        options.Children.Add(new TextBlock { Text = BmsInjectionReportData.EvidenceNotice, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 16), Foreground = TextPresentation.MutedBrush });
        var formats = new StackPanel { Orientation = Orientation.Horizontal }; formats.Children.Add(ExcelBox); formats.Children.Add(PdfBox);
        options.Children.Add(ProtocolTestUi.Row("Report.Formats", formats));
        ParentBox.Text = Path.Combine(Path.GetDirectoryName(ResultDirectory)!, "Reports");
        NameBox.Text = "注入报告_" + Path.GetFileName(ResultDirectory);
        var browse = ProtocolTestUi.Button("Report.Parent", ButtonIcon.Folder);
        browse.Click += (_, _) => { var dialog = new OpenFolderDialog(); if (dialog.ShowDialog(this) == true) ParentBox.Text = dialog.FolderName; };
        var folder = new DockPanel(); DockPanel.SetDock(browse, Dock.Right); folder.Children.Add(browse); folder.Children.Add(ParentBox);
        options.Children.Add(ProtocolTestUi.Row("Report.Parent", folder)); options.Children.Add(ProtocolTestUi.Row("Report.Directory", NameBox));
        options.Children.Add(preview);
        ExcelBox.Checked += (_, _) => Update(); ExcelBox.Unchecked += (_, _) => Update();
        PdfBox.Checked += (_, _) => Update(); PdfBox.Unchecked += (_, _) => Update();
        ParentBox.TextChanged += (_, _) => Update(); NameBox.TextChanged += (_, _) => Update();
        ExportButton.Click += async (_, _) => await ExportAsync();
        close.Click += (_, _) => { if (operation is { IsCompleted: false }) cancellation?.Cancel(); else Close(); };
        Closing += (_, e) =>
        {
            if (operation is not { IsCompleted: false }) return;
            e.Cancel = true; cancellation?.Cancel(); if (!closing) { closing = true; _ = CloseAfterAsync(); }
        };
        Closed += (_, _) => { closed = true; cancellation?.Cancel(); }; Update();
    }
    private void Update()
    {
        if (closed) return;
        var running = operation is { IsCompleted: false };
        options.IsEnabled = !running; progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        close.SetResourceReference(ContentControl.ContentProperty, running ? "Common.Cancel" : "Common.Close");
        ExportButton.IsEnabled = !running && (ExcelBox.IsChecked == true || PdfBox.IsChecked == true);
        try { preview.Text = ProtocolReportExporter.PreviewDirectory(ParentBox.Text, NameBox.Text); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { preview.Text = error.Message; ExportButton.IsEnabled = false; }
    }
    internal Task ExportAsync()
    {
        if (operation is { IsCompleted: false }) return operation;
        operation = ExportCoreAsync(); Update(); return operation;
    }
    private async Task ExportCoreAsync()
    {
        using var source = new CancellationTokenSource(); cancellation = source; Result = null;
        Status.Foreground = TextPresentation.BodyBrush; Status.Text = "正在校验并导出保存结果";
        try
        {
            var request = new BmsInjectionReportRequest(ResultDirectory, ParentBox.Text, NameBox.Text, ExcelBox.IsChecked == true, PdfBox.IsChecked == true);
            Result = await new BmsInjectionReportExporter().ExportAsync(request, source.Token,
                new Progress<string>(message => { if (!closed && !source.IsCancellationRequested) Status.Text = message; }));
            if (!closed) { Status.Foreground = Brushes.DarkGreen; Status.Text = "报告已保存：" + Result.DirectoryPath; }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { if (!closed) Status.Text = "导出已取消，未发布不完整报告。"; }
        catch (Exception error) { if (!closed) { Status.Foreground = Brushes.Firebrick; Status.Text = "导出失败：" + error.Message; } }
        finally { cancellation = null; await Dispatcher.Yield(DispatcherPriority.Background); operation = null; Update(); }
    }
    private async Task CloseAfterAsync()
    { if (operation is { } pending) await pending; await Dispatcher.Yield(DispatcherPriority.Normal); if (!closed) Close(); }
    public async ValueTask DisposeAsync()
    { cancellation?.Cancel(); if (operation is { } pending) await pending; if (!closed) Close(); }
}
