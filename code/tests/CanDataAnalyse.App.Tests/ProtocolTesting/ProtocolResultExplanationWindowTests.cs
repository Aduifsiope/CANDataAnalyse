using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolResultExplanationWindowTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ConstraintFailureExplainsTheActiveConditionActualMismatchAndElapsedTime(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var root = Path.Combine(Path.GetTempPath(), "protocol-explanation-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var source = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets", "protocol-tests", "greenway-m24", "demo");
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        var window = new ProtocolTestWindow(); window.Show();
        try
        {
            await window.OpenCaseFileAsync(Path.Combine(root, "Greenway_AllFeatures.cantest.json"));
            await window.LoadDbcAsync(Path.Combine(root, "Greenway_Matrix_Protocol.dbc")); window.SetInput(Path.Combine(root, "Greenway_AllFeatures.asc"));
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            var explanatoryText = new ProtocolResultExplanation(window.Workspace.Results!.Definition, saved.Summary.Parameters);
            foreach (var assertion in window.DisplayedAssertions)
            {
                var explanation = explanatoryText.For(assertion);
                Assert.That(explanation.Requirement, Does.Not.Contain("Test.Explanation.").And.Not.Contain("--"), assertion.ReasonCode);
                Assert.That(explanation.Conclusion, Does.Not.Contain("Test.Explanation."), assertion.ReasonCode);
                Assert.That(explanation.Steps.Count, Is.GreaterThanOrEqualTo(2), assertion.ReasonCode);
            }
            var audits = await window.Workspace.Results.ReadAuditsPageAsync(0, 100);
            foreach (var audit in audits.Entries)
                Assert.That(explanatoryText.For(audit).Conclusion, Does.Not.Contain("Test.Explanation."));
            var id = window.Workspace.Results!.Definition.Rules.Single(rule => rule.Name.StartsWith("21 /", StringComparison.Ordinal)).Id;
            var index = Enumerable.Range(0, window.DisplayedAssertions.Count).Single(i => window.DisplayedAssertions[i].RuleId == id);
            var grid = (DataGrid)window.FindName("InstanceGrid"); grid.SelectedIndex = index; grid.ScrollIntoView(grid.SelectedItem);
            var box = (RichTextBox)window.FindName("EvidenceText"); var text = ProtocolResultPresentationTests.Text(box);
            var facts = explanatoryText.For(window.DisplayedAssertions[index]).Facts;
            Assert.That(facts.Single(fact => fact.Key == "Test.Explanation.ElapsedLabel").Value, Is.EqualTo("10"));
            Assert.That(text, Does.Contain(ProtocolTestUi.Text("Test.Explanation.ElapsedLabel")));
            Assert.That(text, Does.Contain(english ? "trigger condition remained satisfied" : "主触发成立期间"));
            Assert.That(text, Does.Contain("BMS_SNFrameIndex = 21")); Assert.That(text, Does.Contain("BMS_SNCode = 0"));
            Assert.That(text, Does.Not.Contain("之后条件退出").And.Not.Contain("later condition exit"));
            Assert.That(text, Does.Contain("21.01 s")); Assert.That(text, Does.Not.Contain(root));
            var paragraphs = box.Document.Blocks.OfType<Paragraph>().ToArray();
            Assert.That(paragraphs[0].FontSize, Is.EqualTo(18));
            Assert.That(paragraphs.Any(p => p.FontSize == 15), Is.True, "Section headings have their own size.");
            Assert.That(paragraphs[1].FontSize, Is.EqualTo(12)); Assert.That(paragraphs[1].FontWeight, Is.EqualTo(FontWeights.Normal));
            foreach (var table in box.Document.Blocks.OfType<Table>())
                foreach (var row in table.RowGroups.SelectMany(group => group.Rows.Cast<TableRow>()))
                    Assert.That(row.Cells[0].FontWeight, Is.EqualTo(FontWeights.Normal), "Field labels must not compete with headings.");
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-result-explanation"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(output, english ? "constraint-en.png" : "constraint-zh.png"));
            window.Width = 980; window.Height = 650; await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(output, english ? "constraint-min-en.png" : "constraint-min-zh.png"));
            Assert.That(grid.ActualHeight, Is.GreaterThanOrEqualTo(100));
            await window.OpenResultsAsync(saved.DirectoryPath); grid.SelectedIndex = index;
            Assert.That(ProtocolResultPresentationTests.Text(box), Is.EqualTo(text), "Explanation must use the saved run's facts when reopened.");
            grid.SelectedIndex = Enumerable.Range(0, window.DisplayedAssertions.Count).Single(i => window.DisplayedAssertions[i].ReasonCode == "CONSTRAINT_CONDITION_EXITED");
            var exit = SectionTable(box, "Test.FinalTrigger");
            Assert.That(Cell(exit, "Test.Explanation.SampleAssessment"), Is.EqualTo(ProtocolTestUi.Text("Test.Explanation.NormalExit")));
            foreach (var key in new[] { "Test.Comparison", "Test.ExpectedValue", "Test.ActualValue" })
                Assert.That(((SolidColorBrush)Row(exit, key).Cells[1].Foreground).Color, Is.Not.EqualTo(Colors.Firebrick), "Normal exit is not a violation.");
            var hold = window.Workspace.Results.Definition.Rules.Single(rule => rule.Name.StartsWith("18 /", StringComparison.Ordinal)).Id;
            grid.SelectedIndex = Enumerable.Range(0, window.DisplayedAssertions.Count).Single(i => window.DisplayedAssertions[i].RuleId == hold);
            var target = SectionTable(box, "Test.Target");
            foreach (var key in new[] { "Test.Comparison", "Test.ExpectedValue", "Test.ActualValue" })
                Assert.That(((SolidColorBrush)Row(target, key).Cells[1].Foreground).Color, Is.EqualTo(Colors.Firebrick));
            Assert.That(Cell(target, "Test.ActualValue"), Is.EqualTo("59.9"));
            window.Width = 1420; window.Height = 900; await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var formalOutput = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-formal-evidence"); Directory.CreateDirectory(formalOutput);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(formalOutput, english ? "hold-summary-en.png" : "hold-summary-zh.png"));
            var heading = box.Document.Blocks.OfType<Paragraph>().Single(p => new TextRange(p.ContentStart, p.ContentEnd).Text.Trim() == ProtocolTestUi.Text("Test.Target"));
            heading.BringIntoView(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(formalOutput, english ? "hold-target-en.png" : "hold-target-zh.png"));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); Directory.Delete(root, true); }
    });

    private static Table SectionTable(RichTextBox box, string key)
    {
        var blocks = box.Document.Blocks.Cast<Block>().ToArray();
        var index = Array.FindIndex(blocks, block => block is Paragraph p && new TextRange(p.ContentStart, p.ContentEnd).Text.Trim() == ProtocolTestUi.Text(key));
        Assert.That(index, Is.GreaterThanOrEqualTo(0)); return (Table)blocks[index + 1];
    }
    private static TableRow Row(Table table, string key) => table.RowGroups[0].Rows.Cast<TableRow>().Single(row => ProtocolEvidenceHighlightTests.CellText(row.Cells[0]).TrimEnd(':', '：') == ProtocolTestUi.Text(key));
    private static string Cell(Table table, string key) => ProtocolEvidenceHighlightTests.CellText(Row(table, key).Cells[1]);
}
