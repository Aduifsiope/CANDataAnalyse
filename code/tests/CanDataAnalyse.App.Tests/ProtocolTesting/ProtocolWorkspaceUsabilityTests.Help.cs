using System.IO;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolWorkspaceUsabilityTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void HelpSeparatesOnlineReceiveScopeAndPostRunVerifiedEvidence(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestHelpWindow();
        try
        {
            window.SelectTopic("input");
            Assert.That(window.VisibleText, Does.Contain(english ? "Online Receive" : "在线接收"));
            Assert.That(window.VisibleText, Does.Contain(english ? "Only its Rx frames" : "只有该通道 Rx"));
            Assert.That(window.VisibleText, Does.Not.Contain(english ? "Offline execution only" : "当前只做离线回放"));
            window.SelectTopic("results");
            Assert.That(window.VisibleText, Does.Contain(english ? "frozen byte prefix" : "冻结的字节前缀"));
            Assert.That(window.VisibleText, Does.Contain(english ? "100,000 raw frames" : "10 万原始帧"));
            Assert.That(window.VisibleText, Does.Contain(english ? "never reruns rules" : "不会重跑规则"));
            window.SelectTopic("settings");
            Assert.That(window.VisibleText, Does.Contain(english ? "Reports do not embed complete raw logs" : "报告不嵌入完整原始日志"));
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void HelpDirectoryGroupsNumberedTopicsAndKeepsSearchSelection(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var window = new ProtocolTestHelpWindow("conditions");
        try
        {
            var groups = window.TopicList.Items.Groups?.Cast<CollectionViewGroup>().ToArray();
            Assert.That(groups, Has.Length.EqualTo(6), "The directory must separate workflow, conditions, assertions, execution, review, and authoring.");
            Assert.That(groups!.Select(group => group.Name.ToString()![0]), Is.EqualTo("123456".ToCharArray()));
            Assert.That(groups!.SelectMany(group => group.Items.Cast<ProtocolHelpTopic>()).Select(topic => topic.Id),
                Is.EqualTo(ProtocolTestHelpWindow.Topics.Select(topic => topic.Id)));
            window.SearchBox.Text = "factor=2";
            Assert.That(window.TopicList.Items.Cast<ProtocolHelpTopic>().Select(topic => topic.Id), Does.Contain("conditions"));
            Assert.That(((ProtocolHelpTopic)window.TopicList.SelectedItem).Id, Is.EqualTo("conditions"));
            window.SearchBox.Clear();
            Assert.That(window.TopicList.Items.Groups, Has.Count.EqualTo(6));
            Assert.That(((ProtocolHelpTopic)window.TopicList.SelectedItem).Id, Is.EqualTo("conditions"));
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void HelpModePagesAndNumberedDirectoryRemainReadableAcrossSizesAndLanguageChanges(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var originalLanguage = LocalizationRuntime.Current.CurrentLanguage;
        var window = new ProtocolTestHelpWindow(); window.Show();
        try
        {
            Assert.That(((ProtocolHelpTopic)window.TopicList.SelectedItem).Id, Is.EqualTo("basics"));
            foreach (var id in new[] { "preconditions", "immediate", "response", "hold", "constraint", "authoring", "fields", "checklist" })
            {
                window.SelectTopic(id);
                var selected = (ProtocolHelpTopic)window.TopicList.SelectedItem;
                Assert.That(window.VisibleText, Does.StartWith(selected.DirectoryTitle));
                Assert.That(window.BodyViewer.Document.Blocks.OfType<Paragraph>().Count(p => p.Inlines.OfType<Bold>().Any()), Is.GreaterThanOrEqualTo(3), id);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var item = (ListBoxItem)window.TopicList.ItemContainerGenerator.ContainerFromItem(selected);
                Assert.That(HelpTextBlocks(item).Select(label => label.Text), Does.Contain(selected.DirectoryTitle),
                    "Rendered directory entries must carry their subsection numbers.");
            }
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-help-restructure"); Directory.CreateDirectory(output);
            var suffix = english ? "en" : "zh";
            window.SelectTopic("response");
            ProtocolTestWindowTests.Render(window, 1120, 800, Path.Combine(output, "help-response-" + suffix + ".png"));
            window.Width = 760; window.Height = 500;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.SelectTopic("fields");
            ProtocolTestWindowTests.Render(window, 760, 500, Path.Combine(output, "help-authoring-small-" + suffix + ".png"));
            Assert.That(window.BodyViewer.ExtentHeight, Is.GreaterThan(window.BodyViewer.ViewportHeight));
            Assert.That(window.BodyViewer.ViewportWidth, Is.GreaterThan(250));
            LocalizationRuntime.ChangeLanguage(english ? AppLanguage.SimplifiedChinese : AppLanguage.English);
            Assert.That(((ProtocolHelpTopic)window.TopicList.SelectedItem).Id, Is.EqualTo("fields"));
            Assert.That(window.VisibleText, Does.Contain(english ? "JSON 字段" : "JSON fields"));
            Assert.That(window.TopicList.Items.Groups, Has.Count.EqualTo(6));
        }
        finally { window.Close(); LocalizationRuntime.ChangeLanguage(originalLanguage); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void HelpExplainsDebouncedContinuousChecksWithoutTheOldZeroOnlyRestriction(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestHelpWindow();
        try
        {
            window.SelectTopic("trigger");
            Assert.That(window.VisibleText, Does.Contain(english ? "B is checked from the original t0" : "B 从原始 t0 开始检查"));
            Assert.That(window.VisibleText, Does.Contain(english ? "only a short-pulse audit" : "只记录短脉冲"));
            Assert.That(window.VisibleText, Does.Not.Contain(english ? "require zero trigger debounce" : "要求触发防抖为 0"));
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void HelpUsesReadableSectionsAndExplainsTheInitialTrueTimeline(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestHelpWindow(); window.Show();
        try
        {
            var layout = (Grid)((DockPanel)window.Content).Children[^1];
            var reader = layout.Children.OfType<RichTextBox>().SingleOrDefault();
            Assert.That(reader, Is.Not.Null, "Help must render headings and lists, not a plain-text wall.");
            Assert.That(reader!.IsReadOnly, Is.True);
            window.SelectTopic("initial");
            var text = new TextRange(reader.Document.ContentStart, reader.Document.ContentEnd).Text;
            Assert.That(text, Does.Contain(english ? "Require exit then entry" : "先退出再进入"));
            Assert.That(text, Does.Contain(english ? "Trigger if already true" : "起点已成立立即触发"));
            Assert.That(text, Does.Contain("10 s").And.Contain("15 s").And.Contain("16 s"));
            Assert.That(text, Does.Contain(english ? "recording starts mid-condition" : "从工况中途开始记录"));
            Assert.That(reader.Document.Blocks.OfType<System.Windows.Documents.List>(), Is.Not.Empty);
            Assert.That(reader.Document.Blocks.OfType<Paragraph>().Count(p => p.Inlines.OfType<Bold>().Any()), Is.GreaterThanOrEqualTo(3));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-help-restructure"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 1050, 760, Path.Combine(output, english ? "initial-condition-help-en.png" : "initial-condition-help-zh.png"));
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void EveryHelpTopicRendersListsAndSearchesVisibleContentNotMarkup(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestHelpWindow();
        try
        {
            Assert.That(ProtocolTestHelpWindow.Topics.Select(topic => topic.Id), Is.EquivalentTo(new[]
            { "basics", "input", "settings", "conditions", "trigger", "initial", "preconditions", "assertions", "immediate", "response",
                "hold", "constraint", "retrigger", "parameters", "results", "examples", "limits", "authoring", "fields", "checklist" }));
            foreach (var topic in ProtocolTestHelpWindow.Topics)
            {
                window.SelectTopic(topic.Id);
                Assert.That(window.VisibleText, Does.Contain(topic.Title), topic.Id);
                Assert.That(window.VisibleText, Does.Not.Contain("<FlowDocument").And.Not.Contain("<Bold>"), topic.Id);
                Assert.That(window.BodyViewer.Document.Blocks.OfType<System.Windows.Documents.List>(), Is.Not.Empty, topic.Id);
            }
            window.SearchBox.Text = "FlowDocument"; Assert.That(window.TopicList.Items.Count, Is.Zero);
            window.SearchBox.Text = english ? "recording starts mid-condition" : "从工况中途开始记录";
            Assert.That(window.TopicList.Items.Cast<ProtocolHelpTopic>().Single().Id, Is.EqualTo("initial"));
            window.SelectTopic("conditions"); window.BodyViewer.SelectAll();
            Assert.That(window.BodyViewer.Selection.Text, Does.Contain("factor=2").And.Contain("100 ms"));
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void InitialStateComparisonCanScrollAtTheMinimumSize(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestHelpWindow("initial") { Width = 760, Height = 500 }; window.Show();
        try
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(window.BodyViewer.ExtentHeight, Is.GreaterThan(window.BodyViewer.ViewportHeight));
            window.BodyViewer.ScrollToEnd(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(window.BodyViewer.VerticalOffset, Is.GreaterThan(0));
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-help-restructure"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 760, 500, Path.Combine(output, english ? "initial-condition-small-en.png" : "initial-condition-small-zh.png"));
        }
        finally { window.Close(); }
    });

    [TestCase(TestInitialConditionHandling.RequireExitThenEntry)]
    [TestCase(TestInitialConditionHandling.TriggerIfAlreadyTrue)]
    public void InitialStateHelpTimelineAgreesWithIndependentAscReplay(TestInitialConditionHandling initial) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); var dbc = Path.Combine(root, "initial.dbc"); var log = Path.Combine(root, "initial.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Control: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n SG_ B : 8|8@1+ (1,0) [0|1] \"\" ECU\n");
        var frames = Enumerable.Range(0, 121).Select(i =>
        {
            var time = 10m + i * 0.05m; var a = time < 15m || time >= 16m ? "01" : "00";
            return time.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " 1 100 Rx d 2 " + a + " 01";
        });
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n" + string.Join("\n", frames) + "\n");
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = CreateWindow(root);
        try
        {
            window.SetDefinition(new() { Name = "Initial true help example", Rules = [new() { Name = "Request to contactor", InitialCondition = initial,
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Control", "B", ""), Value = TestOperand.Numeric(1) } }] });
            await window.LoadDbcAsync(dbc); window.SetInput(log); await window.SaveDocumentAsync();
            Assert.That(window.Workspace.Validate(), Is.Empty);
            var result = await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(result.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            var expectedTimes = initial == TestInitialConditionHandling.RequireExitThenEntry ? new[] { 16m } : new[] { 10m, 16m };
            var expectedLines = initial == TestInitialConditionHandling.RequireExitThenEntry ? new[] { 122L } : new[] { 2L, 122L };
            Assert.That(window.DisplayedAssertions.Select(row => row.TriggerSeconds), Is.EqualTo(expectedTimes));
            Assert.That(window.DisplayedAssertions.Select(row => row.TriggerSource.FirstLine), Is.EqualTo(expectedLines));
            Assert.That(window.DisplayedAssertions.All(row => row.Verdict == ProtocolAssertionVerdict.Pass && row.Target!.NumericValue == 1 && row.Target.AgeMilliseconds == 0), Is.True);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    private static IEnumerable<TextBlock> HelpTextBlocks(System.Windows.DependencyObject root)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is TextBlock label) yield return label;
            foreach (var descendant in HelpTextBlocks(child)) yield return descendant;
        }
    }
}
