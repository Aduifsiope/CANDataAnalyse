using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class NativeParameterTable : UserControl
{
    internal sealed record Choice(string label, string value);
    internal sealed record Cell(string value, Choice[]? options = null, bool locked = false, bool invalid = false);
    internal sealed record Column(string Key, string Label, double Width);
    private readonly Func<Cell[][]> snapshot;
    private readonly Func<string, int, string, string, bool> apply;
    private readonly Func<string?> failureReason;
    private readonly TextBox search = ProtocolTestUi.Box();
    private readonly TextBlock count = new() { Foreground = Brushes.DimGray };
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new(4), Visibility = Visibility.Collapsed };
    private readonly CheckBox markAll = new() { IsThreeState = true, ToolTip = "选择所有可见参数" };
    private readonly Button remove, removeCurrent, clear;
    private readonly TextBlock selectedCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 16, 0) };
    private readonly StackPanel tools = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly DockPanel batch = new();
    private Row[] rows = [];
    private ListCollectionView? view;
    private bool changing, removing;
    internal DataGrid Table { get; } = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        CanUserSortColumns = false, CanUserReorderColumns = false, CanUserResizeRows = false,
        RowHeight = 46, EnableRowVirtualization = true, EnableColumnVirtualization = true,
        HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single
    };

    internal NativeParameterTable(string title, IReadOnlyList<Column> columns, Func<Cell[][]> snapshot,
        Func<string, int, string, string, bool> apply, Func<string?> failureReason)
    {
        this.snapshot = snapshot; this.apply = apply; this.failureReason = failureReason;
        BmsInjectionDesignUi.AttachAuthoringStyles(this);
        ListScrolling.EnableRecycling(Table);
        Table.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.F2 || Table.CurrentCell is not { IsValid: true } cell ||
                cell.Column.GetCellContent(cell.Item) is not FieldEditor editor) return;
            editor.FocusInput();
            args.Handled = true;
        };
        var root = new DockPanel { Margin = new(12) };
        var header = new StackPanel { Margin = new(4, 4, 4, 8) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 20 }); header.Children.Add(count);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        search.Width = 200; search.ToolTip = "搜索参数";
        System.Windows.Automation.AutomationProperties.SetName(search, "搜索参数");
        var searchButton = Command("搜索", ButtonIcon.Search, () => { search.Visibility = Visibility.Visible; search.Focus(); });
        search.Visibility = Visibility.Collapsed;
        search.TextChanged += (_, _) => ApplyFilter();
        search.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            search.Clear(); search.Visibility = Visibility.Collapsed; searchButton.Focus(); args.Handled = true;
        };
        tools.Children.Add(search); tools.Children.Add(searchButton);
        var density = Command("表格设置", ButtonIcon.Settings, null);
        density.SetResourceReference(ContentControl.ContentTemplateProperty, "IconOnlyButtonContent");
        density.ToolTip = "表格设置";
        var normal = new MenuItem { Header = "标准行高", IsCheckable = true, IsChecked = true };
        var compact = new MenuItem { Header = "紧凑行高", IsCheckable = true };
        normal.Click += (_, _) => SetDensity(false);
        compact.Click += (_, _) => SetDensity(true);
        var settings = new ContextMenu { PlacementTarget = density, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        settings.Items.Add(normal); settings.Items.Add(compact);
        density.Click += (_, _) => settings.IsOpen = true;
        tools.Children.Add(density);
        removeCurrent = Command("删除当前参数", ButtonIcon.Delete, DeleteCurrent);
        tools.Children.Add(removeCurrent);
        tools.Children.Add(Command("新增参数", ButtonIcon.Add, () => Apply("add", -1), primary: true));
        remove = Command("删除", ButtonIcon.Delete, DeleteSelected, primary: true);
        clear = Command("取消选择", "X", () => SetMarks(false), primary: true);
        batch.Background = (Brush)FindResource("AuthoringFocus"); selectedCount.Foreground = Brushes.White;
        DockPanel.SetDock(clear, Dock.Right); batch.Children.Add(clear);
        DockPanel.SetDock(remove, Dock.Right); batch.Children.Add(remove);
        batch.Children.Add(selectedCount);
        var toolbar = new Grid { Background = new SolidColorBrush(Color.FromRgb(244, 244, 244)), MinHeight = 40 };
        toolbar.Children.Add(tools); toolbar.Children.Add(batch);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        DockPanel.SetDock(notice, Dock.Top); root.Children.Add(notice);
        Table.SetResourceReference(StyleProperty, "ParameterTable");
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(Row.Marked)) { Mode = BindingMode.TwoWay });
        check.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        check.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        Table.Columns.Add(new DataGridTemplateColumn { Header = markAll, CellTemplate = new DataTemplate { VisualTree = check }, Width = new(44), CanUserResize = false });
        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            Table.Columns.Add(new FieldColumn(i, column.Key, column.Label, Edit)
            {
                Header = column.Label, Width = new(column.Width, DataGridLengthUnitType.Star), MinWidth = i == 0 ? 112 : 76
            });
        }
        markAll.Click += (_, _) => SetMarks(!VisibleRows.All(row => row.Marked));
        Table.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(Table, source) is DataGridRow { Item: Row row })
                Table.SelectedItem = row;
        };
        Table.SelectionChanged += (_, _) => UpdateCurrentDelete();
        root.Children.Add(Table); Content = root;
        UpdateMarks();

        void SetDensity(bool useCompact)
        {
            Table.RowHeight = useCompact ? 34 : 46;
            compact.IsChecked = useCompact; normal.IsChecked = !useCompact;
        }
    }

    internal void Refresh(bool rebuild = false)
    {
        if (removing) return;
        var values = snapshot();
        if (rebuild || values.Length != rows.Length || view is null)
        {
            rows = values.Select((cells, index) => new Row(index, cells, UpdateMarks)).ToArray();
            view = new ListCollectionView(rows) { Filter = item => Matches((Row)item) };
            Table.ItemsSource = view;
        }
        else
        {
            for (var i = 0; i < rows.Length; i++)
                for (var j = 0; j < values[i].Length; j++)
                    rows[i].Fields[j].Update(values[i][j]);
            if (search.Text.Length > 0 && !rows.Where(Matches).SequenceEqual(view.Cast<Row>())) ApplyFilter();
        }
        count.Text = $"{rows.Length} 项参数";
        UpdateMarks();
    }

    internal void FocusField(int row, string key)
    {
        if (row < 0 || row >= rows.Length) return;
        search.Clear();
        var item = rows[row];
        var column = Table.Columns.OfType<FieldColumn>().FirstOrDefault(c => c.Key == key) ?? Table.Columns.OfType<FieldColumn>().First();
        Table.SelectedItem = item;
        Table.ScrollIntoView(item, column);
        Table.UpdateLayout();
        if (column.GetCellContent(item) is FieldEditor field) field.FocusInput();
    }

    private bool Matches(Row row)
    {
        var term = search.Text.Trim();
        return term.Length == 0 || row.Fields.Any(field =>
            (field.Value.options?.FirstOrDefault(option => option.value == field.Value.value)?.label ?? field.Value.value)
                .Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    private void ApplyFilter()
    {
        changing = true;
        try
        {
            foreach (var row in rows.Where(row => !Matches(row))) row.Marked = false;
            view?.Refresh();
        }
        finally { changing = false; }
        UpdateMarks();
    }

    private void Edit(Row row, string field, string value)
    {
        if (!IsEnabled || !ReferenceEquals(rows.ElementAtOrDefault(row.Index), row)) return;
        Apply("edit", row.Index, field, value);
    }

    private void Apply(string action, int row, string field = "", string value = "")
    {
        var previousCount = rows.Length;
        var accepted = apply(action, row, field, value);
        ShowNotice(accepted ? "" : failureReason() ?? "修改未提交，请检查当前输入。");
        Refresh();
        if (accepted && action == "add" && rows.Length > previousCount)
            FocusField(rows.Length - 1, "Name");
    }

    private void DeleteCurrent()
    {
        if (CurrentRow is { } row) DeleteRows([row]);
    }

    private void DeleteSelected() =>
        DeleteRows(VisibleRows.Where(row => row.Marked && Matches(row)).OrderByDescending(row => row.Index).ToArray());

    private void DeleteRows(IReadOnlyList<Row> selected)
    {
        var report = new List<string>();
        removing = true;
        try
        {
            foreach (var row in selected)
            {
                var name = row.Fields[0].Value.value;
                report.Add(apply("delete", row.Index, "", "") ? $"已删除：{name}" :
                    $"未删除：{name}。{failureReason() ?? "请检查当前输入。"}");
            }
        }
        finally { removing = false; }
        Refresh(rebuild: true);
        ShowNotice(string.Join(Environment.NewLine, report));
    }

    private void SetMarks(bool value)
    {
        changing = true;
        try { foreach (var row in VisibleRows) row.Marked = value; }
        finally { changing = false; }
        UpdateMarks();
    }

    private IEnumerable<Row> VisibleRows => view?.Cast<Row>() ?? [];
    private Row? CurrentRow => Table.SelectedItem is Row row && view?.Contains(row) == true && Matches(row) ? row : null;
    private void UpdateCurrentDelete() => removeCurrent.IsEnabled = CurrentRow is not null;
    private void UpdateMarks()
    {
        if (changing) return;
        var marked = VisibleRows.Count(row => row.Marked);
        var visible = view?.Count ?? 0;
        markAll.IsChecked = marked == 0 ? false : marked == visible ? true : null;
        markAll.IsEnabled = visible > 0;
        selectedCount.Text = $"已选 {marked} 项";
        batch.Visibility = marked == 0 ? Visibility.Collapsed : Visibility.Visible;
        tools.Visibility = marked == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCurrentDelete();
    }

    private void ShowNotice(string text)
    { notice.Text = text; notice.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }

    private static Button Command(string text, string icon, Action? execute, bool primary = false)
    {
        var button = ProtocolTestUi.Button("Test.Save", icon); button.Content = text;
        button.SetResourceReference(StyleProperty, primary ? "InjectionAuthoringPrimary" : "InjectionAuthoringTool");
        if (execute is not null) button.Click += (_, _) => execute();
        return button;
    }

    private sealed class Row(int index, Cell[] fields, Action onMark) : INotifyPropertyChanged
    {
        internal int Index { get; } = index;
        internal Field[] Fields { get; } = fields.Select(value => new Field(value)).ToArray();
        private bool marked;
        public bool Marked
        {
            get => marked;
            set { if (marked == value) return; marked = value; PropertyChanged?.Invoke(this, new(nameof(Marked))); onMark(); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class Field(Cell value) : INotifyPropertyChanged
    {
        internal Cell Value { get; private set; } = value;
        internal void Update(Cell next)
        {
            if (Value.value == next.value && Value.locked == next.locked && Value.invalid == next.invalid &&
                (Value.options is null ? next.options is null : next.options is not null && Value.options.SequenceEqual(next.options))) return;
            Value = next; PropertyChanged?.Invoke(this, new(nameof(Value)));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class FieldColumn(int index, string key, string label, Action<Row, string, string> edit) : DataGridColumn
    {
        internal string Key { get; } = key;
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var row = (Row)dataItem;
            if (cell.Content is FieldEditor editor && editor.MatchesColumn(Key))
            {
                editor.BindRow(row);
                return editor;
            }
            return new FieldEditor(row, index, label, Key, edit);
        }
        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
    }

    private sealed class FieldEditor : ContentControl
    {
        private readonly int index;
        private readonly string label;
        private readonly string key;
        private readonly Action<Row, string, string> edit;
        private readonly TextBlock display = new()
        {
            Margin = new(4, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        private Row? row;
        private Field? field;
        private bool syncing;
        internal FieldEditor(Row initialRow, int index, string label, string key, Action<Row, string, string> edit)
        {
            this.index = index; this.label = label; this.key = key; this.edit = edit;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Center;
            Content = display;
            DataContextChanged += (_, e) => BindRow(e.NewValue as Row);
            BindRow(initialRow);
        }

        internal void FocusInput()
        {
            if (field is not { Value.locked: false }) return;
            if (ReferenceEquals(Content, display))
            {
                Sync(editing: true);
                UpdateLayout();
            }
            (Content as FrameworkElement)?.Focus();
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (!ReferenceEquals(Content, display) || field is not { Value.locked: false }) return;
            FocusInput();
            if (Content is ComboBox box) box.IsDropDownOpen = true;
            e.Handled = true;
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (IsKeyboardFocusWithin || ReferenceEquals(Content, display) || Content is ComboBox { IsDropDownOpen: true }) return;
                Content = display;
                Sync();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }

        internal bool MatchesColumn(string column) => key == column;

        internal void BindRow(Row? next)
        {
            if (ReferenceEquals(row, next)) return;
            if (field is not null) PropertyChangedEventManager.RemoveHandler(field, FieldChanged, nameof(Field.Value));
            row = next; field = next?.Fields[index];
            Content = display;
            if (field is null) return;
            PropertyChangedEventManager.AddHandler(field, FieldChanged, nameof(Field.Value));
            Sync();
        }

        private void FieldChanged(object? sender, PropertyChangedEventArgs e) => Sync();

        private void Sync(bool editing = false)
        {
            if (field is null) return;
            syncing = true;
            try
            {
                var value = field.Value;
                var caption = value.options?.FirstOrDefault(option => option.value == value.value)?.label ?? value.value;
                display.Text = caption;
                display.Foreground = value.invalid ? Brushes.Firebrick : value.locked ? TextPresentation.MutedBrush : TextPresentation.BodyBrush;
                display.ToolTip = value.invalid ? "当前值无效：" + caption : caption;
                if (!editing && ReferenceEquals(Content, display)) return;
                if (value.options is { } choices)
                {
                    if (Content is not ComboBox box)
                    {
                        box = NameInput(new ComboBox { DisplayMemberPath = nameof(Choice.label), SelectedValuePath = nameof(Choice.value) });
                        box.SelectionChanged += (_, _) => { if (box.SelectedValue is string selected) Commit(selected); };
                        Content = box;
                    }
                    if (box.ItemsSource is not Choice[] previous || !previous.SequenceEqual(choices)) box.ItemsSource = choices;
                    box.SelectedValue = value.value; box.IsEnabled = !value.locked;
                }
                else
                {
                    if (Content is not TextBox box)
                    {
                        box = NameInput(ProtocolTestUi.Box());
                        box.LostKeyboardFocus += (_, _) => Commit(box.Text);
                        box.PreviewKeyDown += (_, args) =>
                        {
                            if (args.Key != Key.Enter) return;
                            Commit(box.Text); args.Handled = true;
                        };
                        Content = box;
                    }
                    box.Text = value.value; box.IsReadOnly = value.locked;
                    if (value.invalid) { box.BorderBrush = Brushes.Firebrick; box.ToolTip = "当前值无效"; }
                    else { box.ClearValue(BorderBrushProperty); box.ClearValue(ToolTipProperty); }
                }
            }
            finally { syncing = false; }
        }

        private T NameInput<T>(T input) where T : FrameworkElement
        {
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            return input;
        }

        private void Commit(string value)
        {
            if (syncing || row is not { } current || field is not { Value: var active } || active.locked || value == active.value) return;
            edit(current, key, value); Sync();
        }
    }
}
