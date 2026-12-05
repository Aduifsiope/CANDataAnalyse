using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class NativeInjectionAuthoringView : UserControl
{
    internal sealed record Case(string name, bool enabled, int preparation, int steps, bool hasDraft = false);
    internal sealed record Snapshot(int selected, Case[] cases, string? name, bool? enabled, string preparationTimeout,
        string[][][] sections, TestInjectionDraft? draft = null);
    private sealed record CaseRow(string Title, string Counts, bool Enabled);
    private sealed record StageView(DockPanel Panel, TextBlock Timeout, TextBlock Empty, DataGrid Table);
    private static readonly string[] TabNames = ["测试前准备", "准备检查", "正式注入", "响应检查"];
    private static readonly string[] SectionNames = ["测试前准备", "准备状态检查", "正式测试注入", "并行响应检查"];
    private static readonly string[] EmptyText = ["暂无准备步骤", "未设置准备条件", "暂无正式注入步骤", "未启用响应检查"];
    private static readonly string[][] Headers =
    [
        ["顺序", "注入参数", "设置值"], ["顺序", "DBC 信号", "期望"],
        ["顺序", "注入参数", "设置值", "间隔"], ["顺序", "DBC 信号", "期望", "期限 / 时长", "起算步骤", "时间容差"]
    ];
    private readonly Func<Snapshot> snapshot;
    private readonly Func<string, int, int, bool> apply;
    private readonly TextBlock name = new() { FontSize = 24, TextWrapping = TextWrapping.Wrap };
    private readonly ToggleButton enabledSwitch = new() { Name = "InjectionTestEnabledSwitch", IsEnabled = false };
    private readonly TabControl tabs = new();
    private readonly StageView[] sections = new StageView[4];
    private Snapshot? model;
    private bool refreshing;
    private readonly Button copy, up, down, delete, basic;
    internal ListBox Cases { get; } = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new(0) };
    internal TabControl Stages => tabs;

    internal NativeInjectionAuthoringView(Func<Snapshot> snapshot, Func<string, int, int, bool> apply)
    {
        this.snapshot = snapshot; this.apply = apply;
        BmsInjectionDesignUi.AttachAuthoringStyles(this);
        var root = new Grid();
        root.ColumnDefinitions.Add(new() { Width = new(288) });
        root.ColumnDefinitions.Add(new());
        var rail = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(244, 244, 244)) };
        var railHeader = new DockPanel { Margin = new(12, 8, 8, 8) };
        var add = Command("新增用例", ButtonIcon.Add, () => Invoke("add"), primary: true);
        DockPanel.SetDock(add, Dock.Right); railHeader.Children.Add(add);
        railHeader.Children.Add(new TextBlock { Text = "用例", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(railHeader, Dock.Top); rail.Children.Add(railHeader);
        Cases.Background = Brushes.Transparent;
        Cases.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "InjectionAuthoringNavItem");
        Cases.SetResourceReference(ItemsControl.ItemTemplateProperty, "InjectionAuthoringCaseRow");
        ListScrolling.EnableRecycling(Cases);
        ScrollViewer.SetHorizontalScrollBarVisibility(Cases, ScrollBarVisibility.Disabled);
        rail.Children.Add(Cases); root.Children.Add(rail);

        var desk = new DockPanel { Margin = new(14, 8, 8, 0) };
        var title = new DockPanel { Margin = new(0, 0, 0, 8) };
        var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        enabledSwitch.SetResourceReference(StyleProperty, "InjectionAuthoringEnabledSwitch");
        AutomationProperties.SetName(enabledSwitch, "启用当前用例");
        enabledSwitch.ToolTip = "启用或停用当前用例";
        enabledSwitch.Checked += (_, _) => { if (!refreshing) Invoke("enable"); };
        enabledSwitch.Unchecked += (_, _) => { if (!refreshing) Invoke("disable"); };
        commands.Children.Add(enabledSwitch);
        copy = Command("复制", ButtonIcon.Copy, () => Invoke("copy"));
        up = Command("上移", ButtonIcon.MoveUp, () => Invoke("up"), iconOnly: true);
        down = Command("下移", ButtonIcon.MoveDown, () => Invoke("down"), iconOnly: true);
        delete = Command("删除", ButtonIcon.Delete, () => Invoke("delete"));
        basic = Command("基本信息", ButtonIcon.Edit, () => Invoke("section", 0));
        foreach (var button in new[] { copy, up, down, delete, basic }) commands.Children.Add(button);
        DockPanel.SetDock(commands, Dock.Right); title.Children.Add(commands);
        title.Children.Add(name);
        DockPanel.SetDock(title, Dock.Top); desk.Children.Add(title);
        for (var i = 0; i < TabNames.Length; i++)
        {
            sections[i] = BuildStage(i);
            tabs.Items.Add(new TabItem { Header = TabNames[i], Content = sections[i].Panel });
        }
        tabs.SelectedIndex = 0;
        desk.Children.Add(tabs); Grid.SetColumn(desk, 1); root.Children.Add(desk); Content = root;
        Cases.SelectionChanged += (_, _) =>
        {
            if (refreshing || Cases.SelectedIndex < 0) return;
            Invoke("select");
        };
    }

    internal void Refresh()
    {
        var next = snapshot();
        refreshing = true;
        try
        {
            if (model is null || !model.cases.SequenceEqual(next.cases))
                Cases.ItemsSource = next.cases.Select((item, i) => new CaseRow(
                    $"{i + 1}. {item.name}", item.hasDraft ? "配置草稿 · 无发送步骤"
                        : $"准备 {item.preparation} 项 / 正式注入 {item.steps} 项", item.enabled)).ToArray();
            Cases.SelectedIndex = next.selected;
            if (model is not null && model.selected != next.selected && Cases.SelectedItem is { } selection)
                Cases.ScrollIntoView(selection);
            name.Text = next.name ?? "暂无用例";
            enabledSwitch.IsEnabled = next.enabled.HasValue;
            enabledSwitch.IsChecked = next.enabled == true;
            copy.IsEnabled = delete.IsEnabled = basic.IsEnabled = next.selected >= 0;
            up.IsEnabled = next.selected > 0;
            down.IsEnabled = next.selected >= 0 && next.selected < next.cases.Length - 1;
            tabs.Visibility = next.selected >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (next.selected >= 0)
                for (var i = 0; i < sections.Length; i++) UpdateStage(i, next);
            model = next;
        }
        finally { refreshing = false; }
    }

    internal void ShowStage(int section)
    {
        if (section > 0 && section <= tabs.Items.Count) tabs.SelectedIndex = section - 1;
    }

    private StageView BuildStage(int index)
    {
        var panel = new DockPanel();
        var header = new DockPanel { Margin = new(8, 4, 4, 6) };
        var edit = Command("编辑", ButtonIcon.Edit, () => Invoke("section", index + 1), primary: true);
        DockPanel.SetDock(edit, Dock.Right); header.Children.Add(edit);
        header.Children.Add(new TextBlock { Text = SectionNames[index], FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
        var timeout = new TextBlock { Margin = new(8, 0, 8, 8) };
        DockPanel.SetDock(timeout, Dock.Top); panel.Children.Add(timeout);
        var empty = new TextBlock { Text = EmptyText[index], Margin = new(8), VerticalAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
        var table = BmsInjectionDesignUi.Table();
        table.MinHeight = 0; table.MaxHeight = double.PositiveInfinity; table.RowHeight = double.NaN; table.MinRowHeight = 36;
        for (var i = 0; i < Headers[index].Length; i++)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            table.Columns.Add(new DataGridTextColumn { Header = Headers[index][i], Binding = new Binding($"[{i}]"), ElementStyle = style,
                Width = i == 0 ? new(48) : new(1, DataGridLengthUnitType.Star) });
        }
        DockPanel.SetDock(empty, Dock.Top);
        panel.Children.Add(empty);
        panel.Children.Add(table);
        return new(panel, timeout, empty, table);
    }

    private void UpdateStage(int index, Snapshot next)
    {
        var stage = sections[index];
        stage.Timeout.Text = "准备检查最长等待：" + next.preparationTimeout;
        stage.Timeout.Visibility = index <= 1 && next.preparationTimeout.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var rows = next.sections.ElementAtOrDefault(index) ?? [];
        var draft = index switch
        {
            0 => next.draft?.Preparation,
            1 => next.draft?.InitialState,
            2 => next.draft?.Input,
            _ => next.draft?.Verification
        };
        stage.Empty.Text = string.IsNullOrWhiteSpace(draft) ? EmptyText[index] : "阶段说明：" + draft;
        stage.Empty.Visibility = rows.Length == 0 || !string.IsNullOrWhiteSpace(draft) ? Visibility.Visible : Visibility.Collapsed;
        stage.Table.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var previous = stage.Table.ItemsSource as string[][];
        if (previous is null || previous.Length != rows.Length || previous.Where((row, i) => !row.SequenceEqual(rows[i])).Any())
            stage.Table.ItemsSource = rows;
    }

    private void Invoke(string action, int section = -1)
    {
        apply(action, Cases.SelectedIndex, section);
        if (action != "section") Refresh();
    }

    private static Button Command(string text, string icon, Action action, bool primary = false, bool iconOnly = false)
    {
        var button = ProtocolTestUi.Button("Test.Save", icon);
        button.Content = text; button.ToolTip = text;
        button.SetResourceReference(StyleProperty, primary ? "InjectionAuthoringPrimary" : "InjectionAuthoringTool");
        if (iconOnly) button.SetResourceReference(ContentControl.ContentTemplateProperty, "IconOnlyButtonContent");
        button.Click += (_, _) => action(); return button;
    }
}
