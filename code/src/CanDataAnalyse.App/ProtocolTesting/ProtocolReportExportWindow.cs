using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolReportExportWindow : Window, IAsyncDisposable
{
    private readonly string resultDirectory;
    private readonly TestCaseDefinition definition;
    private readonly ProtocolRunSummary summary;
    private readonly StackPanel options = new();
    internal CheckBox ExcelBox { get; } = new() { Content = "Excel (.xlsx)", Margin = new(0, 6, 18, 6) };
    internal CheckBox PdfBox { get; } = new() { Content = "PDF (.pdf)", Margin = new(0, 6, 18, 6) };
    internal CheckBox PassBox { get; } = new() { Margin = new(0, 8, 0, 14) };
    internal ComboBox LanguageBox { get; } = new() { MinHeight = 32 };
    internal TextBox ParentBox { get; } = ProtocolTestUi.Box();
    internal TextBox NameBox { get; } = ProtocolTestUi.Box();
    internal TextBlock Preview { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = TextPresentation.MutedBrush, Margin = new(0, 4, 0, 14) };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
    internal Button ExportButton { get; } = ProtocolTestUi.Button("Report.Export", ButtonIcon.Download);
    private readonly Button cancel = ProtocolTestUi.Button("Common.Close", ButtonIcon.Cancel);
    private readonly ProgressBar progress = new() { Height = 8, IsIndeterminate = true, Margin = new(0, 10, 0, 8), Visibility = Visibility.Collapsed };
    private readonly LocalizationSubscription localization;
    private CancellationTokenSource? cancellation;
    private Task? operation;
    private string? inputDirectory, dbcPath;
    private CsvTemplate? template;
    private string defaultName;
    private bool closed, closePending;
    internal ProtocolReportResult? Result { get; private set; }
    internal ProtocolReportExportWindow(string directory, TestCaseDefinition definition, ProtocolRunSummary summary)
    {
        resultDirectory = directory; this.definition = definition; this.summary = summary;
        Width = 720; Height = 570; MinWidth = 540; MinHeight = 530; Background = Brushes.White; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Report.Export"); ProtocolTestUi.AttachFallback(this);
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        var root = new DockPanel { Margin = new(18) }; Content = root;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        cancel.Click += (_, _) => { if (operation is { IsCompleted: false }) cancellation?.Cancel(); else Close(); };
        ExportButton.Click += async (_, _) => await ExportAsync(); buttons.Children.Add(cancel); buttons.Children.Add(ExportButton);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        DockPanel.SetDock(Status, Dock.Bottom); root.Children.Add(Status);
        DockPanel.SetDock(progress, Dock.Bottom); root.Children.Add(progress);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = options }; root.Children.Add(scroll);
        var formats = new StackPanel { Orientation = Orientation.Horizontal }; formats.Children.Add(ExcelBox); formats.Children.Add(PdfBox);
        options.Children.Add(ProtocolTestUi.Row("Report.Formats", formats));
        PassBox.SetResourceReference(ContentControl.ContentProperty, "Report.IncludePass"); options.Children.Add(PassBox);
        LanguageBox.ItemsSource = new[] { new LanguageItem(AppLanguage.SimplifiedChinese, "简体中文"), new LanguageItem(AppLanguage.English, "English") };
        LanguageBox.SelectedItem = LanguageBox.Items.Cast<LanguageItem>().First(item => item.Language == LocalizationRuntime.Current.CurrentLanguage);
        options.Children.Add(ProtocolTestUi.Row("Report.Language", LanguageBox));
        ParentBox.Text = Path.Combine(Path.GetDirectoryName(directory)!, "Reports");
        var folder = ProtocolTestUi.Button("Report.Parent", ButtonIcon.Folder);
        folder.Click += (_, _) => { var dialog = new OpenFolderDialog(); if (dialog.ShowDialog(this) == true) ParentBox.Text = dialog.FolderName; };
        var folderRow = new DockPanel(); DockPanel.SetDock(folder, Dock.Right); folderRow.Children.Add(folder); folderRow.Children.Add(ParentBox);
        options.Children.Add(ProtocolTestUi.Row("Report.Parent", folderRow));
        defaultName = ProtocolReportExporter.DefaultDirectoryName(definition, summary, new(SelectedLanguage)); NameBox.Text = defaultName;
        options.Children.Add(ProtocolTestUi.Row("Report.Directory", NameBox));
        var previewLabel = new TextBlock(); previewLabel.SetResourceReference(TextBlock.TextProperty, "Report.FinalPath"); options.Children.Add(previewLabel); options.Children.Add(Preview);
        var locate = ProtocolTestUi.Button("Report.Relocate", ButtonIcon.Folder); locate.HorizontalAlignment = HorizontalAlignment.Left;
        locate.ContextMenu = new ContextMenu();
        var records = new MenuItem(); records.SetResourceReference(HeaderedItemsControl.HeaderProperty, "Test.Review.LocateInputs");
        records.Click += (_, _) => { var dialog = new OpenFolderDialog(); if (dialog.ShowDialog(this) == true) inputDirectory = dialog.FolderName; };
        var dbc = new MenuItem(); dbc.SetResourceReference(HeaderedItemsControl.HeaderProperty, "Test.Review.LocateDbc");
        dbc.Click += (_, _) => { var dialog = new OpenFileDialog { Filter = ProtocolTestUi.Text("Test.DbcFilter") }; if (dialog.ShowDialog(this) == true) dbcPath = dialog.FileName; };
        locate.ContextMenu.Items.Add(records); locate.ContextMenu.Items.Add(dbc);
        if (summary.CsvTemplateSnapshotHash is not null)
        {
            var csv = new MenuItem(); csv.SetResourceReference(HeaderedItemsControl.HeaderProperty, "Test.SelectTemplate");
            csv.Click += async (_, _) =>
            {
                var dialog = new OpenFileDialog { Filter = ProtocolTestUi.Text("Test.TemplateFilter") };
                if (dialog.ShowDialog(this) != true) return;
                try { template = await Task.Run(() => new CsvTemplateSerializer().Load(dialog.FileName)); }
                catch (Exception error) { Status.Foreground = Brushes.Firebrick; Status.Text = ProtocolTestUi.Format("Report.Failed", error.Message); }
            };
            locate.ContextMenu.Items.Add(csv);
        }
        locate.Click += (_, _) => { locate.ContextMenu.PlacementTarget = locate; locate.ContextMenu.IsOpen = true; }; options.Children.Add(locate);
        ExcelBox.Checked += Changed; ExcelBox.Unchecked += Changed; PdfBox.Checked += Changed; PdfBox.Unchecked += Changed;
        ParentBox.TextChanged += (_, _) => Update(); NameBox.TextChanged += (_, _) => Update();
        NameBox.LostFocus += (_, _) => NameBox.Text = ProtocolReportExporter.SanitizeDirectoryName(NameBox.Text);
        LanguageBox.SelectionChanged += (_, _) =>
        {
            var previous = defaultName; defaultName = ProtocolReportExporter.DefaultDirectoryName(definition, summary, new(SelectedLanguage));
            if (NameBox.Text == previous) NameBox.Text = defaultName; Update();
        };
        localization = new(Update); Closed += (_, _) => { closed = true; cancellation?.Cancel(); localization.Dispose(); };
        Closing += (_, args) =>
        {
            if (operation is not { IsCompleted: false }) return;
            args.Cancel = true; cancellation?.Cancel();
            if (!closePending) { closePending = true; _ = CloseAfterAsync(); }
        };
        Update();
        void Changed(object sender, RoutedEventArgs args) => Update();
    }
    internal AppLanguage SelectedLanguage => (LanguageBox.SelectedItem as LanguageItem)?.Language ?? AppLanguage.SimplifiedChinese;
    private void Update()
    {
        if (closed) return;
        var running = operation is { IsCompleted: false };
        progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        options.IsEnabled = !running; ExportButton.IsEnabled = !running && (ExcelBox.IsChecked == true || PdfBox.IsChecked == true);
        cancel.SetResourceReference(ContentControl.ContentProperty, running ? "Common.Cancel" : "Common.Close");
        try { Preview.Text = ProtocolReportExporter.PreviewDirectory(ParentBox.Text, NameBox.Text); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { Preview.Text = error.Message; ExportButton.IsEnabled = false; }
    }
    internal Task ExportAsync()
    {
        if (operation is { IsCompleted: false }) return operation;
        var task = ExportCoreAsync(); operation = task; Update(); return task;
    }
    private async Task ExportCoreAsync()
    {
        using var source = new CancellationTokenSource(); cancellation = source; Result = null;
        Status.Foreground = TextPresentation.BodyBrush; Status.Text = ProtocolTestUi.Text("Report.Exporting");
        try
        {
            var request = new ProtocolReportRequest(resultDirectory, ParentBox.Text, NameBox.Text, SelectedLanguage, ExcelBox.IsChecked == true,
                PdfBox.IsChecked == true, PassBox.IsChecked == true) { InputDirectory = inputDirectory, DbcPath = dbcPath,
                    CsvTemplate = template is null ? null : template with { FrameTextMappings = template.EffectiveFrameTextMappings } };
            Result = await new ProtocolReportExporter().ExportAsync(request, source.Token);
            if (!closed) { Status.Foreground = Result.Warnings.Count > 0 ? Brushes.DarkGoldenrod : Brushes.DarkGreen; Status.Text = ProtocolTestUi.Format("Report.Completed", Result.DirectoryPath);
                if (Result.Warnings.Count > 0) Status.Text += "\n" + ProtocolTestUi.Text("Report.EvidenceWarnings"); }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { if (!closed) Status.Text = ProtocolTestUi.Text("Report.Canceled"); }
        catch (Exception error)
        {
            if (!closed)
            {
                var key = "Report.Error." + error.Message; var message = ProtocolTestUi.Text(key);
                Status.Foreground = Brushes.Firebrick; Status.Text = ProtocolTestUi.Format("Report.Failed", message == key ? error.Message : message + " (" + error.Message + ")");
            }
        }
        finally { cancellation = null; await Dispatcher.Yield(DispatcherPriority.Background); operation = null; Update(); }
    }
    private async Task CloseAfterAsync() { if (operation is { } pending) await pending; await Dispatcher.Yield(DispatcherPriority.Normal); if (!closed) Close(); }
    public async ValueTask DisposeAsync() { cancellation?.Cancel(); if (operation is { } pending) await pending; if (!closed) Close(); }
    private sealed record LanguageItem(AppLanguage Language, string Label) { public override string ToString() => Label; }
}
