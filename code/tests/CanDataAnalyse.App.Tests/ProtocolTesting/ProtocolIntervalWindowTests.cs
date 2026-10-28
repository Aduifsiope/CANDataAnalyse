using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolIntervalWindowTests
{
    [TestCase(TestComparison.Inside, 99, false, false)]
    [TestCase(TestComparison.Inside, 100, true, true)]
    [TestCase(TestComparison.Inside, 200, true, false)]
    [TestCase(TestComparison.Inside, 201, false, true)]
    [TestCase(TestComparison.Outside, 99, true, false)]
    [TestCase(TestComparison.Outside, 100, false, true)]
    [TestCase(TestComparison.Outside, 200, false, false)]
    [TestCase(TestComparison.Outside, 201, true, true)]
    public void EditorSavingReplayAndEvidenceShareClosedIntervalSemantics(TestComparison comparison, int raw, bool matches, bool english)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var root = Path.Combine(Path.GetTempPath(), "interval-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "independent.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Packed: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\n SG_ B : 8|8@1+ (0.1,0) [0|25.5] \"V\" ECU\n");
        await File.WriteAllTextAsync(asc, $"base hex timestamps absolute\n0.99 1 100 Rx d 2 00 {raw:X2}\n1 1 100 Rx d 2 01 {raw:X2}\n");
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { Name = "Customer " + Guid.NewGuid(), Parameters = [
                new() { Name = "Low", Unit = "V", DefaultValue = TestOperand.Numeric(10) }, new() { Name = "High", Unit = "V", DefaultValue = TestOperand.Numeric(20) }],
                Rules = [new() { Name = "Rule " + Guid.NewGuid(),
                    Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", "B", "V"), Value = TestOperand.Numeric(1) } }] });
            await window.LoadDbcAsync(dbc); window.SetInput(asc);
            var editor = window.CurrentRuleEditor!.TargetEditor;
            editor.ComparisonBox.SelectedValue = comparison;
            if (english)
            {
                editor.ValueEditor.ModeBox.SelectedValue = "Parameter"; editor.ValueEditor.ParameterBox.SelectedValue = "Low";
                editor.UpperValueEditor.ModeBox.SelectedValue = "Parameter"; editor.UpperValueEditor.ParameterBox.SelectedValue = "High";
            }
            else { editor.ValueEditor.NumberBox.Text = "10"; editor.UpperValueEditor.NumberBox.Text = "20"; }
            Assert.That(editor.TryRead(out var configured), Is.True);
            Assert.That(configured.UpperValue, Is.EqualTo(english ? TestOperand.Reference("High") : TestOperand.Numeric(20)));
            var path = Path.Combine(root, "case.cantest.json"); await window.SaveDocumentAsync(path); await window.OpenCaseFileAsync(path);
            editor = window.CurrentRuleEditor!.TargetEditor;
            Assert.That(editor.TryRead(out var reopened), Is.True); Assert.That(reopened, Is.EqualTo(configured));
            if (raw == 201)
            {
                var screenshot = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-closed-interval", "editor-" + comparison + "-" + (english ? "en" : "zh") + ".png");
                ProtocolTestWindowTests.Render(window, 1180, 850, screenshot);
                editor.UpperValueEditor.BringIntoView();
                ProtocolTestWindowTests.Render(window, 1180, 850, screenshot);
            }
            var run = await window.RunTestsAsync(Path.Combine(root, "run"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(matches ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
            Assert.That(window.DisplayedAssertions.Single().Target!.NumericValue, Is.EqualTo(raw / 10m));
            var box = (RichTextBox)window.FindName("EvidenceText"); var table = ProtocolEvidenceHighlightTests.TargetTable(box);
            foreach (var key in new[] { "Test.Comparison", "Test.ExpectedValue", "Test.ActualValue" })
            {
                var row = table.RowGroups[0].Rows.Single(row => ProtocolEvidenceHighlightTests.CellText(row.Cells[0]).TrimEnd(':', '：') == ProtocolTestUi.Text(key));
                Assert.That(((SolidColorBrush)row.Cells[1].Foreground).Color == Colors.Firebrick, Is.EqualTo(!matches));
                if (key == "Test.ExpectedValue") Assert.That(ProtocolEvidenceHighlightTests.CellText(row.Cells[1]), Is.EqualTo("[10, 20]"));
            }
            var text = ProtocolResultPresentationTests.Text(box);
            Assert.That(text, Does.Contain("[10, 20]").And.Not.Contain("尚未开放").And.Not.Contain("Unavailable"));
            await window.OpenResultsAsync(run.DirectoryPath); Assert.That(ProtocolResultPresentationTests.Text(box), Is.EqualTo(text));
            if (raw == 201) ProtocolTestWindowTests.Render(window, 1180, 850, Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-closed-interval", comparison + "-" + (english ? "en" : "zh") + ".png"));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); Directory.Delete(root, true); }
    });

    [Test]
    public void InvalidUpperTextCanBeRecoveredAndDoesNotAffectSingleValueComparisons() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var condition = new TestSignalCondition { Comparison = TestComparison.Inside, Value = TestOperand.Numeric(10), UpperValue = TestOperand.Numeric(20) };
        var editor = new ProtocolConditionEditor(condition, [], []);
        editor.UpperValueEditor.NumberBox.Text = "bad-upper";
        Assert.That(editor.TryRead(out _), Is.False);
        var recovery = new Dictionary<string, string>(); Assert.That(editor.TryRead(out var draft, recovery, "Target"), Is.True);
        Assert.That(recovery["Target.UpperValue"], Is.EqualTo("bad-upper"));
        var restored = new ProtocolConditionEditor(draft, [], []); restored.RestoreRecovery(recovery, "Target");
        Assert.That(restored.UpperValueEditor.NumberBox.Text, Is.EqualTo("bad-upper")); Assert.That(restored.TryRead(out _), Is.False);
        restored.ComparisonBox.SelectedValue = TestComparison.Greater;
        Assert.That(restored.TryRead(out var single), Is.True); Assert.That(single.UpperValue, Is.Null);
        await Task.CompletedTask;
    });
}
