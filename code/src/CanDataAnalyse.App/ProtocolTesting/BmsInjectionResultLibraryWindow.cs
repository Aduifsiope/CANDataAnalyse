using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionResultLibraryWindow : Window
{
    private readonly BmsInjectionResultLibrary library;
    private readonly Action<string> onDeleted;
    private readonly Func<string, bool> confirmDelete;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Button refresh = CaptionedButton("刷新", ButtonIcon.Refresh);
    private readonly Button delete = CaptionedButton("删除所选", ButtonIcon.Delete);
    private readonly Button open = CaptionedButton("打开结果", ButtonIcon.Folder);
    private readonly CheckBox selectAll = new() { ToolTip = "全选可删除结果", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock selection = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 10, 0, 10) };
    private readonly DataGrid results = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, CanUserReorderColumns = false,
        SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
        EnableRowVirtualization = true
    };
    private IReadOnlyList<MarkedResult> rows = [];
    private bool working, deleting, closed, updatingMarks;
    internal string? SelectedPath { get; private set; }
    private BmsInjectionResultEntry? SelectedEntry => (results.SelectedItem as MarkedResult)?.Entry;

    internal BmsInjectionResultLibraryWindow(BmsInjectionResultLibrary library, Action<string> onDeleted, Func<string, bool>? confirmDelete = null)
    {
        this.library = library;
        this.onDeleted = onDeleted;
        this.confirmDelete = confirmDelete ?? (message => MessageBox.Show(this, message, "删除运行结果",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
        Title = "运行结果"; Width = 830; Height = 520; MinWidth = 650; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);

        var layout = new DockPanel { Margin = new(16) };
        var title = new TextBlock { Text = Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 10) };
        DockPanel.SetDock(title, Dock.Top); layout.Children.Add(title);
        var toolbar = new DockPanel { Margin = new(0, 0, 0, 10) };
        refresh.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(refresh, Dock.Right); toolbar.Children.Add(refresh);
        var folder = ProtocolTestUi.Row("Test.OutputFolder", new TextBox
        {
            Text = library.Root, IsReadOnly = true, ToolTip = library.Root, VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 32, Padding = new(6, 2, 6, 2)
        });
        folder.Margin = new(0); toolbar.Children.Add(folder);
        DockPanel.SetDock(toolbar, Dock.Top); layout.Children.Add(toolbar);

        var footer = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var close = CaptionedButton("关闭", ButtonIcon.Cancel); close.IsCancel = true;
        open.IsDefault = true; open.Margin = new(0);
        open.SetResourceReference(StyleProperty, "PrimaryCommandButtonStyle");
        actions.Children.Add(delete); actions.Children.Add(close); actions.Children.Add(open);
        DockPanel.SetDock(actions, Dock.Right); footer.Children.Add(actions);
        status.Margin = new(0, 0, 12, 0); footer.Children.Add(status);
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        DockPanel.SetDock(selection, Dock.Bottom); layout.Children.Add(selection);

        results.SetResourceReference(StyleProperty, "ParameterTable");
        var checkbox = new FrameworkElementFactory(typeof(CheckBox));
        checkbox.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        checkbox.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        checkbox.SetBinding(AutomationProperties.NameProperty, new Binding("Entry.SuiteName") { StringFormat = "勾选删除：{0}" });
        checkbox.SetBinding(IsEnabledProperty, new Binding("Entry.CanDelete"));
        checkbox.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(MarkedResult.IsMarked)) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(selectAll, "全选可删除结果");
        results.Columns.Add(new DataGridTemplateColumn { Header = selectAll, Width = 38, CanUserSort = false,
            CellTemplate = new DataTemplate { VisualTree = checkbox } });
        AddColumn("用例集", nameof(BmsInjectionResultEntry.SuiteName), new DataGridLength(1, DataGridLengthUnitType.Star));
        AddColumn("运行时间", nameof(BmsInjectionResultEntry.DisplayTime), 160, nameof(BmsInjectionResultEntry.RunTime));
        AddColumn("归档状态", nameof(BmsInjectionResultEntry.Status), 160);
        AddColumn("磁盘占用", nameof(BmsInjectionResultEntry.DisplaySize), 90, nameof(BmsInjectionResultEntry.SizeBytes), right: true);
        layout.Children.Add(results); Content = layout;

        Loaded += async (_, _) => await RefreshAsync();
        Closing += (_, e) => e.Cancel = deleting;
        Closed += (_, _) => { closed = true; lifetime.Cancel(); lifetime.Dispose(); };
        refresh.Click += async (_, _) => await RefreshAsync();
        delete.Click += async (_, _) => await DeleteSelectedAsync();
        open.Click += (_, _) => OpenSelected();
        selectAll.Click += (_, _) => ToggleAll();
        results.SelectionChanged += (_, _) => UpdateActions();
        results.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Left && e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(results, source) is DataGridRow { Item: MarkedResult row } &&
                ReferenceEquals(row.Entry, SelectedEntry) && !IsCheckBox(source))
                OpenSelected();
        };
        UpdateActions();
    }

    private static Button CaptionedButton(string caption, string icon)
    {
        var button = ProtocolTestUi.Button("Common.Close", icon);
        button.Content = caption;
        return button;
    }

    private void AddColumn(string title, string property, DataGridLength width, string? sortBy = null, bool right = false)
    {
        var column = new DataGridTextColumn { Header = title, Binding = new Binding("Entry." + property), Width = width,
            SortMemberPath = "Entry." + (sortBy ?? property),
            ElementStyle = (Style)FindResource(right ? "ParameterTableNumber" : "ParameterTableText") };
        if (right) column.HeaderStyle = (Style)FindResource("ParameterTableNumberHeader");
        results.Columns.Add(column);
    }

    private async Task RefreshAsync(string? notice = null)
    {
        if (working || closed) return;
        var previous = SelectedEntry?.DirectoryPath;
        var marked = rows.Where(row => row.IsMarked).Select(row => row.Entry.DirectoryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        working = true; status.Foreground = TextPresentation.MutedBrush; status.Text = "正在读取运行结果…"; status.ToolTip = null; UpdateActions();
        var token = lifetime.Token;
        try
        {
            var entries = await Task.Run(() => library.List(token), token);
            if (closed) return;
            rows = entries.Select(entry =>
            {
                var row = new MarkedResult(entry) { IsMarked = marked.Contains(entry.DirectoryPath) };
                row.PropertyChanged += (_, _) => { if (!updatingMarks) UpdateActions(); };
                return row;
            }).ToArray();
            results.ItemsSource = rows;
            results.SelectedItem = rows.FirstOrDefault(row => BmsInjectionResultLibrary.IsSameDirectory(previous, row.Entry.DirectoryPath));
            var count = entries.Count == 0 ? "暂无运行结果" : $"共 {entries.Count} 项";
            status.Text = notice is null ? count : $"{notice}，{count}";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (closed) return;
            rows = []; results.ItemsSource = null;
            status.Foreground = Brushes.Firebrick; status.Text = $"读取结果目录失败：{error.Message}";
        }
        finally { working = false; if (!closed) UpdateActions(); }
    }

    private async Task DeleteSelectedAsync()
    {
        if (working) return;
        var entries = rows.Where(row => row.IsMarked && row.Entry.CanDelete).Select(row => row.Entry).ToArray();
        if (entries.Length == 0) return;
        var preview = string.Join("\n", entries.Take(5).Select(entry => $"{entry.SuiteName} · {entry.DisplayTime} · {entry.DisplaySize}"));
        if (entries.Length > 5) preview += $"\n另有 {entries.Length - 5} 项";
        if (entries.Length == 1) preview += "\n" + entries[0].DirectoryPath;
        if (!confirmDelete($"确定永久删除勾选的 {entries.Length} 项运行结果及其证据文件？此操作不可撤销。\n\n{preview}")) return;

        working = deleting = true; status.Text = "正在删除运行结果…"; UpdateActions();
        BmsInjectionResultDeleteBatch batch;
        try { batch = await Task.Run(() => library.DeleteMany(entries.Select(entry => entry.DirectoryPath))); }
        finally { working = deleting = false; }
        foreach (var path in batch.Deleted) onDeleted(path);
        await RefreshAsync($"已删除 {batch.Deleted.Count} 项");
        if (batch.Failed.Count > 0 && !closed)
        {
            var details = string.Join("\n", batch.Failed.Take(6).Select(failure =>
            {
                var entry = entries.First(entry => entry.DirectoryPath == failure.DirectoryPath);
                return $"{entry.SuiteName} · {entry.DisplayTime}：{failure.Reason}";
            }));
            if (batch.Failed.Count > 6) details += $"\n另有 {batch.Failed.Count - 6} 项未删除。";
            status.Foreground = Brushes.Firebrick;
            status.Text = $"已删除 {batch.Deleted.Count} 项，未删除 {batch.Failed.Count} 项";
            status.ToolTip = details;
        }
    }

    private void ToggleAll()
    {
        var eligible = rows.Where(row => row.Entry.CanDelete).ToArray();
        var mark = eligible.Any(row => !row.IsMarked);
        updatingMarks = true;
        try { foreach (var row in eligible) row.IsMarked = mark; }
        finally { updatingMarks = false; UpdateActions(); }
    }

    private void OpenSelected()
    {
        if (working || SelectedEntry is not { CanOpen: true } entry) return;
        SelectedPath = entry.DirectoryPath;
        DialogResult = true;
    }

    private void UpdateActions()
    {
        refresh.IsEnabled = !working;
        results.IsEnabled = !working;
        open.IsEnabled = !working && SelectedEntry?.CanOpen == true;
        var marked = rows.Count(row => row.IsMarked);
        var eligible = rows.Count(row => row.Entry.CanDelete);
        selectAll.IsEnabled = !working && eligible != 0;
        selectAll.IsChecked = marked == 0 ? false : marked == eligible ? true : null;
        delete.IsEnabled = !working && marked > 0;
        var path = SelectedEntry?.DirectoryPath;
        selection.Text = marked == 0 ? path ?? string.Empty : path is null ? $"已勾选 {marked} 项" : $"已勾选 {marked} 项 · {path}";
        selection.ToolTip = SelectedEntry?.DirectoryPath;
    }

    private static bool IsCheckBox(DependencyObject source)
    {
        for (DependencyObject? item = source; item is Visual && item is not DataGridCell; item = VisualTreeHelper.GetParent(item))
            if (item is CheckBox) return true;
        return false;
    }

    private sealed class MarkedResult(BmsInjectionResultEntry entry) : INotifyPropertyChanged
    {
        public BmsInjectionResultEntry Entry { get; } = entry;
        private bool marked;
        public bool IsMarked
        {
            get => marked;
            set
            {
                if (!Entry.CanDelete || value == marked) return;
                marked = value;
                PropertyChanged?.Invoke(this, new(nameof(IsMarked)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
