using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolCaseLibraryWindow : Window
{
    private readonly ProtocolCaseLibrary library;
    private readonly bool injectionOnly;
    private readonly CancellationTokenSource cancellation = new();
    private readonly LocalizationSubscription localization;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 90, Margin = new(0, 8, 0, 0) };
    private readonly Button open = ProtocolTestUi.Button("Test.Open", ButtonIcon.Folder);
    private readonly Button refresh = ProtocolTestUi.Button("Test.Library.Refresh", ButtonIcon.Refresh);
    private readonly List<(DataGridColumn Column, string Key)> headers = [];
    private IReadOnlyList<ProtocolCaseEntry> entries = [];
    private Task refreshing = Task.CompletedTask;
    private bool closed;
    public string? SelectedPath { get; private set; }
    internal TextBox SearchBox { get; } = ProtocolTestUi.Box();
    internal DataGrid CaseGrid { get; } = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true, EnableColumnVirtualization = true, RowHeight = 32 };

    public ProtocolCaseLibraryWindow(ProtocolCaseLibrary library, bool injectionOnly = false)
    {
        this.library = library;
        this.injectionOnly = injectionOnly;
        Width = 1000; Height = 620; MinWidth = 760; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this); SetResourceReference(TitleProperty, injectionOnly ? "Injection.Library.Title" : "Test.Library.Title");
        var layout = new DockPanel { Margin = new(16) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 0, 0) };
        var external = ProtocolTestUi.Button("Test.Library.Other", ButtonIcon.Folder);
        external.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = ProtocolTestUi.Text("Test.CaseFilter"), InitialDirectory = library.Root };
            if (dialog.ShowDialog(this) == true) { SelectedPath = dialog.FileName; DialogResult = true; }
        };
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true;
        open.IsDefault = true; open.IsEnabled = false; open.Click += (_, _) => ChooseSelected();
        commands.Children.Add(external); commands.Children.Add(cancel); commands.Children.Add(open);
        DockPanel.SetDock(commands, Dock.Bottom); layout.Children.Add(commands);
        DockPanel.SetDock(status, Dock.Bottom); layout.Children.Add(status);
        DockPanel.SetDock(detail, Dock.Bottom); layout.Children.Add(detail);
        var top = new StackPanel { Margin = new(0, 0, 0, 12) };
        top.Children.Add(ProtocolTestUi.Row("Test.Library.Directory", new TextBox { Text = library.Root, IsReadOnly = true, MinHeight = 30 }));
        var search = new DockPanel(); DockPanel.SetDock(refresh, Dock.Right); search.Children.Add(refresh);
        search.Children.Add(ProtocolTestUi.Row("Test.Library.Search", SearchBox)); top.Children.Add(search);
        DockPanel.SetDock(top, Dock.Top); layout.Children.Add(top);
        AddColumn("Test.CaseName", "Name", new(2, DataGridLengthUnitType.Star));
        AddColumn("Test.Version", "Version", new(90));
        AddColumn(injectionOnly ? "Injection.Library.CaseCount" : "Test.Rules", injectionOnly ? "InjectionTestCount" : "RuleCount", new(85));
        AddColumn("Test.Library.Modified", "Modified", new(140)); AddColumn("Test.Library.File", "RelativePath", new(2, DataGridLengthUnitType.Star));
        AddColumn("Test.Library.Status", "Status", new(100));
        layout.Children.Add(CaseGrid); Content = layout;
        SearchBox.TextChanged += (_, _) => Filter();
        refresh.Click += async (_, _) => await RefreshAsync();
        CaseGrid.SelectionChanged += (_, _) =>
        {
            var entry = CaseGrid.SelectedItem as ProtocolCaseEntry;
            open.IsEnabled = entry is { Problem: null };
            detail.Text = entry is null ? "" : entry.FilePath + (entry.Problem is null ? "" : "\n" + entry.Problem);
        };
        CaseGrid.MouseDoubleClick += (_, e) =>
        { if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(CaseGrid, source) is DataGridRow) ChooseSelected(); };
        localization = new(() => { foreach (var (column, key) in headers) column.Header = ProtocolTestUi.Text(key); Filter(); });
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => { closed = true; cancellation.Cancel(); cancellation.Dispose(); localization.Dispose(); };
    }

    internal Task RefreshAsync()
    {
        if (closed) return Task.CompletedTask;
        return refreshing.IsCompleted ? refreshing = RefreshCoreAsync() : refreshing;
    }
    private async Task RefreshCoreAsync()
    {
        refresh.IsEnabled = false; status.Text = ProtocolTestUi.Text("Test.Library.Loading");
        try { entries = await library.ScanAsync(cancellation.Token, injectionOnly); if (!closed) Filter(); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) { if (!closed) status.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message); }
        finally { if (!closed) refresh.IsEnabled = true; }
    }
    private void Filter()
    {
        var selected = CaseGrid.SelectedItem as ProtocolCaseEntry; var term = SearchBox.Text.Trim();
        var visible = entries.Where(e => string.IsNullOrEmpty(term) || e.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            e.RelativePath.Contains(term, StringComparison.OrdinalIgnoreCase) || e.Version.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        CaseGrid.ItemsSource = visible; CaseGrid.SelectedItem = visible.FirstOrDefault(e => e.FilePath == selected?.FilePath) ?? visible.FirstOrDefault();
        status.Text = ProtocolTestUi.Format("Test.Library.Count", visible.Length, entries.Count, entries.Count(e => e.Problem is not null));
    }
    private void ChooseSelected()
    {
        if (CaseGrid.SelectedItem is not ProtocolCaseEntry { Problem: null } selected) return;
        SelectedPath = selected.FilePath; DialogResult = true;
    }
    private void AddColumn(string key, string binding, DataGridLength width)
    {
        var column = new DataGridTextColumn { Header = ProtocolTestUi.Text(key), Binding = new System.Windows.Data.Binding(binding), Width = width };
        CaseGrid.Columns.Add(column); headers.Add((column, key));
    }
}
