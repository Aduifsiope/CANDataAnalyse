using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class InjectionOnlyWindowTests
{
    [Test]
    public void DefaultAndNewExposeOnlyInjectionViews() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try
        {
            Assert.That(window.InjectionEditor, Is.Not.Null);
            Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Tests, Is.Empty);
            var tabs = (TabControl)window.FindName("WorkspaceTabs");
            Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("InjectionExecutionTab")));
            Assert.That(tabs.Items.Cast<TabItem>().Where(t => t.Visibility == Visibility.Visible)
                .Select(t => t.Name), Is.EqualTo(new[] { "InjectionExecutionTab", "RulesTab", "InjectionHistoryTab" }));
            foreach (var name in new[] { "ObservationRulesTab", "ResultsTab", "UpgradeInjectionButton", "OfflineModeButton",
                "OnlineModeButton", "SelectLogButton", "SelectTemplateButton", "CaseSettingsButton" })
                Assert.That(((UIElement)window.FindName(name)).Visibility, Is.EqualTo(Visibility.Collapsed), name);
            Assert.That(((Button)window.FindName("ExportReportsButton")).Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((Button)window.FindName("ExportReportsButton")).IsEnabled, Is.False);
            Assert.That(((TabControl)window.FindName("DesignTabs")).Items, Does.Contain(window.FindName("ParametersTab")));
            Assert.That(((Button)window.FindName("CancelInjectionButton")).Visibility, Is.EqualTo(Visibility.Visible));
            ((Button)window.FindName("NewCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(window.Workspace.Document.Definition.FormatVersion, Is.EqualTo(TestCaseDefinition.InjectionFormatVersion));
            Assert.That(window.InjectionEditor, Is.Not.Null);
            window.Show();
            ((Button)window.FindName("ProtocolHelpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var help = window.OwnedWindows.Cast<Window>().Single();
            Assert.That(help, Is.Not.InstanceOf<ProtocolTestHelpWindow>());
            var document = ((FlowDocumentScrollViewer)help.Content).Document;
            var headings = document.Blocks.OfType<Paragraph>().Where(p => p.FontWeight == FontWeights.SemiBold)
                .Select(p => new TextRange(p.ContentStart, p.ContentEnd).Text.Trim()).ToArray();
            var expectedHeadings = new[] { "Design", "Parameters", "Run", "Preview", "Response", "Stop", "Files" }
                .Select(section => ProtocolTestUi.Text($"Injection.Help.{section}.Title"))
                .Concat(["一次设置全部单体电压", "响应误差时间", "结果中的证据报文", "导出注入测试报告"]);
            Assert.That(headings, Is.EqualTo(expectedHeadings));
            Assert.That(new TextRange(document.ContentStart, document.ContentEnd).Text,
                Does.Contain(ProtocolTestUi.Text("Injection.Help.Response.Body")).And.Contain("结果中的证据报文").And.Contain("导出注入测试报告").And.Contain(BmsInjectionReportData.EvidenceNotice));
            Assert.That(((Button)window.FindName("ProtocolHelpButton")).ToolTip, Is.EqualTo(ProtocolTestUi.Text("Injection.Help.Title")));
            help.Close();
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void LegacyOpenRecoveryResultsAndDropsDoNotReplaceCurrentState() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var directory = Path.Combine(Path.GetTempPath(), "injection-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var window = new ProtocolTestWindow();
        try
        {
            var path = Path.Combine(directory, "legacy.cantest.json");
            await new TestCaseFileStore().SaveAsync(path, new() { Name = "Legacy" });
            var current = window.Workspace.Document.Definition;
            var execution = window.InjectionExecution;
            await ExpectInvalidDataAsync(() => window.OpenCaseFileAsync(path));
            var revision = new TestCaseRevision(Guid.NewGuid(), path, path, 1, DateTimeOffset.UtcNow,
                null, "", new() { Name = "Legacy" });
            await ExpectInvalidDataAsync(() => window.RestoreRevisionAsync(revision, true));
            await window.OpenResultsAsync(directory);
            await window.ImportDroppedFilesAsync(new[] { path });
            Assert.That(window.Workspace.Document.Definition, Is.SameAs(current));
            Assert.That(window.InjectionExecution, Is.SameAs(execution));
            Assert.That(window.Workspace.Results, Is.Null);
            Assert.That(File.Exists(path), Is.True);
            Assert.That(window.CanAcceptInputFiles(new[] { Path.Combine(directory, "old.asc") }), Is.False);
            Assert.That(window.CanAcceptInputFiles(new[] { Path.Combine(directory, "input.dbc") }), Is.True);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(directory, true); }
    });

    private static async Task ExpectInvalidDataAsync(Func<Task> operation)
    {
        // Do not nest NUnit's synchronous Dispatcher pump inside RunOnDispatcher.
        Exception? failure = null;
        try { await operation(); } catch (Exception exception) { failure = exception; }
        Assert.That(failure, Is.TypeOf<InvalidDataException>());
    }
}
