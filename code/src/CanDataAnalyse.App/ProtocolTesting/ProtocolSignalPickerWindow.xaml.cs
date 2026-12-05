using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.ProtocolTesting;

internal partial class ProtocolSignalPickerWindow : Window
{
    private readonly ProtocolSignalPickerModel model;
    private bool updating;
    internal ProtocolSignalChoice? SelectedSignal { get; private set; }

    internal ProtocolSignalPickerWindow(IReadOnlyList<ProtocolSignalChoice> signals, ProtocolSignalChoice? selected)
    {
        model = new(signals, selected);
        InitializeComponent(); ProtocolTestUi.AttachFallback(this);
        updating = true;
        NodeFilter.ItemsSource = new[] { "全部发送节点" }.Concat(model.Nodes); NodeFilter.SelectedIndex = 0;
        KindFilter.ItemsSource = new[] { "全部类型", "枚举", "数值" }; KindFilter.SelectedIndex = 0;
        DatabaseSummary.Text = $"当前 DBC · {model.TotalMessageCount} 个报文 · {model.TotalSignalCount} 个信号";
        updating = false;
        RefreshMessages();
        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            if (MessageList.SelectedItem is { } message) MessageList.ScrollIntoView(message);
            if (SignalList.SelectedItem is { } signal) SignalList.ScrollIntoView(signal);
        };
    }

    private void Filter_Changed(object sender, RoutedEventArgs args)
    {
        if (updating || !IsInitialized) return;
        model.Filter(SearchBox.Text, NodeFilter.SelectedIndex > 0 ? NodeFilter.SelectedItem?.ToString() ?? "" : "",
            KindFilter.SelectedIndex > 0 ? KindFilter.SelectedItem?.ToString() ?? "" : "");
        RefreshMessages();
    }
    private void ClearSearch_Click(object sender, RoutedEventArgs args) { SearchBox.Clear(); SearchBox.Focus(); }
    private void RefreshMessages()
    {
        updating = true;
        MessageList.ItemsSource = model.Messages; MessageList.SelectedItem = model.SelectedMessage;
        MessageCount.Text = $"CAN 报文 · {model.Messages.Count} 项";
        updating = false; RefreshSignals();
    }
    private void MessageList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updating) return;
        model.SelectMessage(MessageList.SelectedItem as ProtocolSignalPickerMessage); RefreshSignals();
    }
    private void RefreshSignals()
    {
        updating = true;
        SignalList.ItemsSource = model.VisibleSignals; SignalList.SelectedItem = model.Candidate;
        MessageName.Text = model.SelectedMessage?.Name ?? "信号";
        MessageSummary.Text = model.SelectedMessage?.Summary ?? "请调整搜索或筛选条件";
        EmptyMessage.Visibility = model.VisibleSignals.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        updating = false; RefreshDetails();
    }
    private void SignalList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updating) return;
        model.SelectSignal(SignalList.SelectedItem as ProtocolSignalChoice); RefreshDetails();
    }
    private void RefreshDetails()
    {
        var choice = model.Candidate;
        ConfirmButton.IsEnabled = choice is not null;
        CandidateSummary.Text = choice?.DisplayIdentity ?? "尚未选择"; CandidateSummary.ToolTip = CandidateSummary.Text;
        DetailPanel.Children.Clear();
        if (choice is null) { DetailPanel.Children.Add(Caption("没有匹配的信号")); return; }
        var signal = choice.Signal; var message = choice.Message;
        DetailPanel.Children.Add(Heading(signal.Name)); DetailPanel.Children.Add(Caption(message.Name));
        var fields = new Grid { Margin = new(0, 12, 0, 0) };
        fields.ColumnDefinitions.Add(new() { Width = new(92) }); fields.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        AddField("CAN ID", $"0x{message.Id:X}（{message.Id}）"); AddField("帧格式", message.Format == CanFrameFormat.Extended ? "扩展帧" : "标准帧");
        AddField("协议", ProtocolSignalIdentityText.Protocol(message.ProtocolRule.RequiredProtocol));
        AddField("发送节点", message.Transmitter); AddField("报文周期", message.CycleTime is { } cycle ? $"{Number(cycle.Milliseconds)} ms" : "未定义");
        AddField("单位", string.IsNullOrEmpty(signal.Unit) ? "无" : signal.Unit);
        AddField("物理范围", $"{Number(signal.Minimum)} ~ {Number(signal.Maximum)}");
        AddField("起始位 / 长度", $"{signal.StartBit} / {signal.Length} bit"); AddField("字节序", signal.ByteOrder.ToString());
        AddField("数值类型", signal.IsSigned ? "有符号" : "无符号"); AddField("系数 / 偏移", $"{Number(signal.Factor)} / {Number(signal.Offset)}");
        DetailPanel.Children.Add(fields);
        if (signal.ValueDescriptions.Count > 0)
        {
            DetailPanel.Children.Add(Heading("枚举定义", true));
            foreach (var value in signal.ValueDescriptions.OrderBy(value => value.RawValue))
                DetailPanel.Children.Add(new TextBlock { Text = $"{value.RawValue} = {value.Text}", TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 3) });
        }
        DetailPanel.Children.Add(Heading("报文位分布", true));
        DetailPanel.Children.Add(Caption("每行 1 字节，位序从 7 到 0"));
        var bitSet = new HashSet<int>(); var bit = signal.StartBit;
        for (var index = 0; index < signal.Length; index++)
        { bitSet.Add(bit); bit = signal.ByteOrder == SignalByteOrder.Intel ? bit + 1 : bit % 8 == 0 ? bit + 15 : bit - 1; }
        var grid = new UniformGrid { Columns = 8 };
        for (var index = 0; index < message.Dlc * 8; index++)
        {
            var position = index / 8 * 8 + 7 - index % 8;
            var label = new TextBlock { Text = position.ToString(CultureInfo.InvariantCulture), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            grid.Children.Add(new Border { Child = label, Padding = new(0, 3, 0, 3), Margin = new(1),
                Background = bitSet.Contains(position) ? new SolidColorBrush(Color.FromRgb(190, 213, 255)) : new SolidColorBrush(Color.FromRgb(234, 239, 245)),
                ToolTip = $"bit {position}" });
        }
        DetailPanel.Children.Add(grid);

        void AddField(string label, string value)
        {
            var row = fields.RowDefinitions.Count; fields.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var name = Caption(label); name.Margin = new(0, 4, 7, 4); Grid.SetRow(name, row); fields.Children.Add(name);
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4), FontSize = 12 };
            Grid.SetRow(text, row); Grid.SetColumn(text, 1); fields.Children.Add(text);
        }
    }
    private void Confirm_Click(object sender, RoutedEventArgs args) => ConfirmSelection();
    internal void ConfirmSelection()
    {
        if (model.Candidate is null) return;
        SelectedSignal = model.Candidate; DialogResult = true;
    }
    private void SignalList_MouseDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (ItemsControl.ContainerFromElement(SignalList, args.OriginalSource as DependencyObject) is ListBoxItem { DataContext: ProtocolSignalChoice signal })
        { model.SelectSignal(signal); ConfirmSelection(); args.Handled = true; }
    }
    private void Window_PreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.OriginalSource is not TextBox || args.Key is not (Key.Down or Key.Up)) return;
        var index = SignalList.SelectedIndex + (args.Key == Key.Down ? 1 : -1);
        if (SignalList.Items.Count > 0)
        { SignalList.SelectedIndex = Math.Clamp(index, 0, SignalList.Items.Count - 1); SignalList.ScrollIntoView(SignalList.SelectedItem); }
        args.Handled = true;
    }
    private static string Number(double? value) => value?.ToString("G", CultureInfo.CurrentCulture) ?? "未定义";
    private static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = TextPresentation.MutedBrush, Margin = new(0, 4, 0, 0) };
    private static TextBlock Heading(string text, bool section = false) => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = section ? 13 : 15, FontWeight = FontWeights.SemiBold, Margin = new(0, section ? 16 : 0, 0, 4) };
}
