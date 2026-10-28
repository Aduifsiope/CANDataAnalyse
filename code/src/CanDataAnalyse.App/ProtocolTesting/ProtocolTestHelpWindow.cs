using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolHelpTopic(string Id, string Number, string GroupId)
{
    public string Title => ProtocolTestUi.Text("Test.Help." + Id + ".Title");
    public string DirectoryTitle => Number + "  " + Title;
    public string GroupTitle => Number.Split('.')[0] + ". " + ProtocolTestUi.Text("Test.Help.Group." + GroupId);
    public string Markup => ProtocolTestUi.Text("Test.Help." + Id + ".Body").Trim();
    public string Body => string.Join("\n", XDocument.Parse(Markup).Descendants(XName.Get("Paragraph", "http://schemas.microsoft.com/winfx/2006/xaml/presentation"))
        .Select(paragraph => paragraph.Value));
}

internal sealed class ProtocolTestHelpWindow : Window
{
    internal static IReadOnlyList<ProtocolHelpTopic> Topics { get; } = Array.AsReadOnly(new[]
    {
        new ProtocolHelpTopic("basics", "1.1", "start"), new("input", "1.2", "start"), new("settings", "1.3", "start"),
        new("conditions", "2.1", "conditions"), new("trigger", "2.2", "conditions"), new("initial", "2.3", "conditions"), new("preconditions", "2.4", "conditions"),
        new("assertions", "3.1", "assertions"), new("immediate", "3.2", "assertions"), new("response", "3.3", "assertions"),
        new("hold", "3.4", "assertions"), new("constraint", "3.5", "assertions"), new("retrigger", "3.6", "assertions"),
        new("parameters", "4.1", "execution"), new("results", "4.2", "execution"),
        new("examples", "5.1", "review"), new("limits", "5.2", "review"),
        new("authoring", "6.1", "authoring"), new("fields", "6.2", "authoring"), new("checklist", "6.3", "authoring")
    });
    internal ListBox TopicList { get; } = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    internal TextBox SearchBox { get; } = ProtocolTestUi.Box();
    internal RichTextBox BodyViewer { get; } = new() { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new(16) };
    private readonly TextBlock copyStatus = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Foreground = TextPresentation.MutedBrush, Margin = new(12, 0, 12, 0) };
    internal string VisibleText => new TextRange(BodyViewer.Document.ContentStart, BodyViewer.Document.ContentEnd).Text;
    private readonly LocalizationSubscription localization;

    public ProtocolTestHelpWindow(string topic = "basics")
    {
        Width = 1120; Height = 800; MinWidth = 760; MinHeight = 500; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Test.Help.Title");
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        var topicText = new FrameworkElementFactory(typeof(TextBlock));
        topicText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        topicText.SetBinding(TextBlock.TextProperty, new Binding(nameof(ProtocolHelpTopic.DirectoryTitle)));
        topicText.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 5, 4, 5));
        TopicList.ItemTemplate = new DataTemplate { VisualTree = topicText };
        var groupText = new FrameworkElementFactory(typeof(TextBlock));
        groupText.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        groupText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        groupText.SetValue(TextBlock.ForegroundProperty, TextPresentation.HeadingBrush);
        groupText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        groupText.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 16, 4, 6));
        TopicList.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = groupText } });
        ScrollViewer.SetHorizontalScrollBarVisibility(TopicList, ScrollBarVisibility.Disabled);
        var layout = new DockPanel { Margin = new(16) };
        var actions = new DockPanel { Margin = new(0, 10, 0, 0) };
        var close = ProtocolTestUi.Button("Common.Close", ButtonIcon.Cancel); close.IsCancel = true;
        close.Click += (_, _) => Close(); DockPanel.SetDock(close, Dock.Right); actions.Children.Add(close);
        var copy = ProtocolTestUi.Button("Test.Help.CopyGuide", ButtonIcon.Copy);
        copy.Click += (_, _) => CopyAuthoringGuide(); DockPanel.SetDock(copy, Dock.Left); actions.Children.Add(copy);
        actions.Children.Add(copyStatus); DockPanel.SetDock(actions, Dock.Bottom); layout.Children.Add(actions);
        var search = ProtocolTestUi.Row("Test.Help.Search", SearchBox); search.Margin = new(0, 0, 0, 12);
        DockPanel.SetDock(search, Dock.Top); layout.Children.Add(search);
        var body = new Grid(); body.ColumnDefinitions.Add(new() { Width = new(250), MinWidth = 180 });
        body.ColumnDefinitions.Add(new() { Width = new(12) }); body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        body.Children.Add(TopicList); Grid.SetColumn(BodyViewer, 2); body.Children.Add(BodyViewer); layout.Children.Add(body); Content = layout;
        TopicList.SelectionChanged += (_, _) => ShowSelectedTopic();
        SearchBox.TextChanged += (_, _) => RefreshTopics();
        localization = new(() => { copyStatus.Text = ""; RefreshTopics(); }); Closed += (_, _) => localization.Dispose();
        RefreshTopics(); SelectTopic(topic);
    }
    internal void SelectTopic(string id)
    {
        SearchBox.Text = "";
        TopicList.SelectedItem = Topics.FirstOrDefault(t => t.Id == id) ?? Topics[0];
        if (TopicList.SelectedItem is { } selected) TopicList.ScrollIntoView(selected);
    }
    private void ShowSelectedTopic()
    {
        if (TopicList.SelectedItem is not ProtocolHelpTopic selected) { BodyViewer.Document = new(); return; }
        // Only compiled application resources supply XAML; search text and user files are never parsed here.
        var document = (FlowDocument)XamlReader.Parse(selected.Markup);
        document.PagePadding = new(16); document.ColumnWidth = double.PositiveInfinity;
        document.FontSize = TextPresentation.BodySize; document.FontWeight = FontWeights.Normal; document.Foreground = TextPresentation.BodyBrush; document.LineHeight = 20;
        foreach (var heading in document.Blocks.OfType<Paragraph>().Where(paragraph => paragraph.FontSize > TextPresentation.BodySize))
        {
            heading.FontSize = TextPresentation.SectionSize; heading.Foreground = TextPresentation.HeadingBrush;
            heading.Margin = new(0, 18, 0, 8); heading.LineHeight = 24;
        }
        document.Resources.Add(typeof(Paragraph), new Style(typeof(Paragraph)) { Setters = { new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 8)) } });
        document.Resources.Add(typeof(System.Windows.Documents.List), new Style(typeof(System.Windows.Documents.List))
        { Setters = { new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 14)), new Setter(Block.PaddingProperty, new Thickness(24, 0, 0, 0)) } });
        var title = TextPresentation.Title(selected.DirectoryTitle);
        if (document.Blocks.FirstBlock is { } first) document.Blocks.InsertBefore(first, title); else document.Blocks.Add(title);
        BodyViewer.Document = document; BodyViewer.ScrollToHome();
    }
    private void RefreshTopics()
    {
        var id = (TopicList.SelectedItem as ProtocolHelpTopic)?.Id;
        var term = SearchBox.Text.Trim();
        var visible = Topics.Where(t => string.IsNullOrEmpty(term) || t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || t.Body.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        var view = new ListCollectionView(visible);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProtocolHelpTopic.GroupTitle)));
        TopicList.ItemsSource = view; TopicList.SelectedItem = null;
        TopicList.SelectedItem = visible.FirstOrDefault(t => t.Id == id) ?? visible.FirstOrDefault();
    }

    private void CopyAuthoringGuide()
    {
        try
        {
            Clipboard.SetText(ProtocolTestAuthoringGuide.Load(LocalizationRuntime.Current.CurrentLanguage));
            copyStatus.SetResourceReference(TextBlock.TextProperty, "Test.Help.GuideCopied");
        }
        catch (ExternalException)
        {
            copyStatus.SetResourceReference(TextBlock.TextProperty, "Test.Help.CopyRetry");
        }
    }
}
