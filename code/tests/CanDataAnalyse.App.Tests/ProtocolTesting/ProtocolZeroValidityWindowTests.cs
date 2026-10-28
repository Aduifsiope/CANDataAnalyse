using System.IO;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolZeroValidityWindowTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ManualZeroCanBeEnteredSavedRunAndReopenedWithoutDefaulting(bool expired) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var root = Path.Combine(Path.GetTempPath(), "zero-validity-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "independent.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 8 ECU\n SG_ B : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
        await File.WriteAllTextAsync(asc, "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n" + (expired ? "0.9999999" : "1") + " 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n");
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { Name = "Manual zero", Rules = [new() { Name = "Independent zero validity",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) } }] });
            await window.LoadDbcAsync(dbc); window.SetInput(asc);
            var editor = window.CurrentRuleEditor!.TargetEditor;
            editor.ValidityBox.SelectedValue = TestDataValidityMode.Manual; editor.ValidityValueBox.Text = "0";
            var path = Path.Combine(root, "case.cantest.json"); await window.SaveDocumentAsync(path); await window.OpenCaseFileAsync(path);
            Assert.That(window.CurrentRuleEditor!.TargetEditor.ValidityValueBox.Text, Is.EqualTo("0"));
            Assert.That(await window.Workspace.ValidateAsync(), Is.Empty);
            var run = await window.RunTestsAsync(Path.Combine(root, "run"));
            var expected = expired ? ProtocolAssertionVerdict.Indeterminate : ProtocolAssertionVerdict.Pass;
            Assert.That(window.DisplayedAssertions.Single().Verdict, Is.EqualTo(expected));
            Assert.That(window.DisplayedAssertions.Single().Target!.DataValidity.Milliseconds, Is.Zero);
            Assert.That(window.DisplayedAssertions.Single().Target!.DataValidity.Source, Is.EqualTo(TestDataValiditySource.ManualOverride));
            var before = ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText"));
            await window.OpenResultsAsync(run.DirectoryPath);
            Assert.That(window.DisplayedAssertions.Single().Verdict, Is.EqualTo(expected));
            Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")), Is.EqualTo(before));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });
}
