using System.IO;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolDebouncedContinuousWindowTests
{
    [TestCase(TestAssertionMode.ContinuousHold, false)]
    [TestCase(TestAssertionMode.ContinuousHold, true)]
    [TestCase(TestAssertionMode.ContinuousConstraint, false)]
    [TestCase(TestAssertionMode.ContinuousConstraint, true)]
    public void SavedCaseAndRunOverridePreservePreconfirmationEvidence(TestAssertionMode mode, bool parameter) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var root = Path.Combine(Path.GetTempPath(), "debounced-continuous-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "independent.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 8 ECU\n SG_ B : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
        await File.WriteAllTextAsync(asc, "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00\n1.04 CAN 1 Status: active\n");
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        try
        {
            window.SetDefinition(new() { Name = "Filtered continuous", Parameters = parameter
                ? [new() { Name = "Debounce", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(0) }] : [],
                Rules = [new() { Name = "Independent filtered continuous", AssertionMode = mode,
                    HoldMilliseconds = parameter ? TestOperand.Reference("Debounce") : TestOperand.Numeric(20),
                    ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(40) : null,
                    Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) } }] });
            await window.LoadDbcAsync(dbc); window.SetInput(asc);
            var path = Path.Combine(root, "case.cantest.json");
            await window.SaveDocumentAsync(path); await window.OpenCaseFileAsync(path);
            Assert.That(await window.Workspace.ValidateAsync(), Is.Empty);
            var run = await window.RunTestsAsync(Path.Combine(root, "run"), parameter ? new Dictionary<string, TestOperand> { ["Debounce"] = TestOperand.Numeric(20) } : null);
            Assert.That(run.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Check();
            var before = ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText"));
            await window.OpenResultsAsync(run.DirectoryPath);
            Check();
            Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")), Is.EqualTo(before));

            void Check()
            {
                var row = window.DisplayedAssertions.Single();
                Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
                Assert.That(row.TriggerSeconds, Is.EqualTo(1m));
                Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
                Assert.That(row.ObservationSeconds, Is.EqualTo(1.01m));
                Assert.That(row.Target!.Source.FirstLine, Is.EqualTo(5));
                Assert.That(row.Target.NumericValue, Is.Zero);
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });
}
