using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal partial class BmsInjectionParameterPickerWindow : Window
{
    private readonly BmsInjectionParameterPickerModel model;
    private bool updating;
    internal BmsInjectionParameterChoice? SelectedParameter { get; private set; }

    internal BmsInjectionParameterPickerWindow(bool ordinaryOnly, ushort? selected)
    {
        model = new(ordinaryOnly, selected);
        InitializeComponent(); ProtocolTestUi.AttachFallback(this);
        var categoryStyle = new Style(typeof(ListBoxItem), (Style)FindResource(typeof(ListBoxItem)));
        var unavailable = new DataTrigger { Binding = new System.Windows.Data.Binding("IsAvailable"), Value = false };
        unavailable.Setters.Add(new Setter(IsEnabledProperty, false)); unavailable.Setters.Add(new Setter(OpacityProperty, 0.45));
        categoryStyle.Triggers.Add(unavailable); CategoryList.ItemContainerStyle = categoryStyle;
        DictionarySummary.Text = $"{BmsInjectionParameters.ProtocolVersion.Replace("/", " / ")} · {model.ParameterCount} 个参数 · {model.CommandCount} 个专用命令";
        RefreshCategories();
        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            if (CategoryList.SelectedItem is { } category) CategoryList.ScrollIntoView(category);
            if (ParameterList.SelectedItem is { } parameter) ParameterList.ScrollIntoView(parameter);
        };
    }
    private void Search_Changed(object sender, RoutedEventArgs args)
    { if (updating || !IsInitialized) return; model.Filter(SearchBox.Text); RefreshCategories(); }
    private void ClearSearch_Click(object sender, RoutedEventArgs args) { SearchBox.Clear(); SearchBox.Focus(); }
    private void RefreshCategories()
    {
        updating = true; CategoryList.ItemsSource = model.Categories; CategoryList.SelectedItem = model.SelectedCategory; updating = false;
        RefreshParameters();
    }
    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    { if (updating) return; model.SelectCategory(CategoryList.SelectedItem as BmsInjectionPickerCategory); RefreshParameters(); }
    private void RefreshParameters()
    {
        updating = true;
        ParameterList.ItemsSource = model.VisibleParameters; ParameterList.SelectedItem = model.Candidate;
        CategoryName.Text = model.SelectedCategory?.Name ?? "参数"; ParameterCount.Text = $"{model.VisibleParameters.Count} 项";
        EmptyMessage.Visibility = model.VisibleParameters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        updating = false; RefreshDetails();
    }
    private void ParameterList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    { if (updating) return; model.SelectParameter(ParameterList.SelectedItem as BmsInjectionParameterChoice); RefreshDetails(); }
    private void RefreshDetails()
    {
        var choice = model.Candidate;
        ConfirmButton.IsEnabled = choice is not null;
        CandidateSummary.Text = choice?.Identity ?? "尚未选择"; CandidateSummary.ToolTip = CandidateSummary.Text;
        CandidateScope.Text = choice?.Summary ?? "请调整搜索条件"; CandidateScope.ToolTip = CandidateScope.Text;
        DetailPanel.Children.Clear();
        if (choice is null) { DetailPanel.Children.Add(Caption("没有匹配的参数")); return; }
        DetailPanel.Children.Add(new TextBlock { Text = choice.IsCommand ? "专用命令" : model.SelectedCategory?.Name,
            Foreground = choice.IsClearAll ? Brushes.Firebrick : TextPresentation.MutedBrush, FontSize = 12 });
        DetailPanel.Children.Add(Heading(choice.Name)); DetailPanel.Children.Add(Caption($"{choice.Identifier} · {choice.Key}"));
        var fields = new Grid { Margin = new(0, 14, 0, 0) };
        fields.ColumnDefinitions.Add(new() { Width = new(85) }); fields.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        AddField("参数编号", choice.Identifier); AddField("显示单位", choice.Unit); AddField("分辨率", choice.Resolution);
        AddField("编码类型", choice.Encoding); AddField("可用操作", choice.Operations); DetailPanel.Children.Add(fields);
        DetailPanel.Children.Add(Heading("作用范围", true)); DetailPanel.Children.Add(Caption(choice.Scope));
        if (choice.Notes.Length > 0) { DetailPanel.Children.Add(Heading("参数约束", true)); DetailPanel.Children.Add(Caption(choice.Notes)); }
        if (choice.IsCommand)
        {
            DetailPanel.Children.Add(new Border { Margin = new(0, 18, 0, 0), Padding = new(10), BorderThickness = new(3, 0, 0, 0),
                BorderBrush = Brushes.Peru, Background = new SolidColorBrush(Color.FromRgb(255, 246, 235)), Child = new TextBlock
                { Text = choice.IsClearAll ? "这是全部清除命令，不是取消某一个参数。" : "这是一次设置全部有效单体电压的命令，不是单节设置。",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.SaddleBrown } });
        }
        void AddField(string label, string value)
        {
            var row = fields.RowDefinitions.Count; fields.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var name = Caption(label); name.Margin = new(0, 5, 8, 5); Grid.SetRow(name, row); fields.Children.Add(name);
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 5, 0, 5) };
            Grid.SetRow(text, row); Grid.SetColumn(text, 1); fields.Children.Add(text);
        }
    }
    private void Confirm_Click(object sender, RoutedEventArgs args) => ConfirmSelection();
    internal void ConfirmSelection()
    { if (model.Candidate is null) return; SelectedParameter = model.Candidate; DialogResult = true; }
    private void ParameterList_MouseDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (ItemsControl.ContainerFromElement(ParameterList, args.OriginalSource as DependencyObject) is ListBoxItem { DataContext: BmsInjectionParameterChoice choice })
        { model.SelectParameter(choice); ConfirmSelection(); args.Handled = true; }
    }
    private void Window_PreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.OriginalSource is not TextBox || args.Key is not (Key.Down or Key.Up)) return;
        if (ParameterList.Items.Count > 0)
        { ParameterList.SelectedIndex = Math.Clamp(ParameterList.SelectedIndex + (args.Key == Key.Down ? 1 : -1), 0, ParameterList.Items.Count - 1); ParameterList.ScrollIntoView(ParameterList.SelectedItem); }
        args.Handled = true;
    }
    private static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = TextPresentation.MutedBrush, Margin = new(0, 5, 0, 0), LineHeight = 19 };
    private static TextBlock Heading(string text, bool section = false) => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = section ? 13 : 17, FontWeight = FontWeights.SemiBold, Margin = new(0, section ? 20 : 14, 0, 5) };
}
