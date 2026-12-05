using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolParameterPicker : Window
{
    internal sealed record Choice(string Name, string Value, string Description);
    private sealed record Row(int Index, Choice Choice);
    internal TextBox Search { get; } = ProtocolTestUi.Box();
    internal DataGrid Table { get; } = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        CanUserSortColumns = false, EnableRowVirtualization = true, SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column
    };
    private int picked = -1;

    private ProtocolParameterPicker(Window? owner, string title, IReadOnlyList<Choice> choices, int selected)
    {
        Title = title; Owner = owner; ShowInTaskbar = false;
        Width = 720; Height = 480; MinWidth = 480; MinHeight = 340;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ProtocolTestUi.AttachFallback(this);
        BmsInjectionDesignUi.AttachAuthoringStyles(this);
        ListScrolling.EnableRecycling(Table);
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        var root = new DockPanel { Margin = new(16) };
        var header = new StackPanel { Margin = new(0, 0, 0, 12) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 22, Margin = new(0, 0, 0, 10) });
        var searchRow = new DockPanel();
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
        DockPanel.SetDock(count, Dock.Right); searchRow.Children.Add(count); searchRow.Children.Add(Search);
        System.Windows.Automation.AutomationProperties.SetName(Search, "搜索参数名称或说明");
        Search.ToolTip = "搜索参数名称或说明";
        header.Children.Add(searchRow); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var footer = new DockPanel { Margin = new(0, 12, 0, 0) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = ProtocolTestUi.Button("Test.Cancel", "X"); cancel.Content = "取消"; cancel.IsCancel = true;
        var confirm = ProtocolTestUi.Button("Test.Save", ButtonIcon.Apply); confirm.Content = "使用此参数"; confirm.IsDefault = true;
        confirm.SetResourceReference(StyleProperty, "InjectionAuthoringPrimary");
        commands.Children.Add(cancel); commands.Children.Add(confirm);
        DockPanel.SetDock(commands, Dock.Right); footer.Children.Add(commands);
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
        footer.Children.Add(preview); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        Table.SetResourceReference(StyleProperty, "ParameterTable");
        Table.Columns.Add(new DataGridTextColumn { Header = "参数名称", Binding = new Binding("Choice.Name"), Width = new(1, DataGridLengthUnitType.Star) });
        Table.Columns.Add(new DataGridTextColumn { Header = "默认值", Binding = new Binding("Choice.Value"), Width = new(130) });
        root.Children.Add(Table); Content = root;
        var rows = choices.Select((choice, i) => new Row(i, choice)).ToArray();
        var view = new ListCollectionView(rows) { Filter = item => item is Row row &&
            (row.Choice.Name.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
             row.Choice.Description.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) };
        Table.ItemsSource = view;
        Table.SelectedItem = rows.ElementAtOrDefault(selected);
        Table.SelectionChanged += (_, _) => UpdateSelection();
        Search.TextChanged += (_, _) =>
        {
            var previous = Table.SelectedItem;
            view.Refresh();
            Table.SelectedItem = previous is not null && view.Contains(previous) ? previous : null;
            UpdateSelection();
        };
        Search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down) || Table.Items.Count == 0) return;
            Table.SelectedIndex = Math.Clamp(Table.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Table.Items.Count - 1);
            Table.ScrollIntoView(Table.SelectedItem); e.Handled = true;
        };
        Table.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(Table, e.OriginalSource as DependencyObject) is DataGridRow) Confirm();
        };
        confirm.Click += (_, _) => Confirm();
        Loaded += (_, _) => Search.Focus();
        UpdateSelection();

        void UpdateSelection()
        {
            count.Text = view.Count + " 项";
            var choice = (Table.SelectedItem as Row)?.Choice;
            preview.Text = choice is null ? (view.Count == 0 ? "没有匹配的参数" : "未选择") :
                string.Join(" · ", new[] { choice.Name, choice.Value, choice.Description }.Where(s => s.Length > 0));
            confirm.IsEnabled = choice is not null;
        }
        void Confirm()
        {
            if (Table.SelectedItem is not Row row) return;
            picked = row.Index; DialogResult = true;
        }
    }

    internal static int Show(Window? owner, string title, IReadOnlyList<Choice> choices, int selected)
    {
        var dialog = new ProtocolParameterPicker(owner, title, choices, selected);
        return dialog.ShowDialog() == true ? dialog.picked : -1;
    }
}
