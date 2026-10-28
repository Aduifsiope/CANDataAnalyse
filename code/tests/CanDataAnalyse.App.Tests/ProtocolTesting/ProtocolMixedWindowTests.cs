using System.Globalization;
using System.IO;
using System.Windows.Controls;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolMixedWindowTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void MixedEndpointVerdictsSurviveStorageReopeningAndTheFormalEvidenceView(bool csv) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "mixed-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "independent.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (2,3) [3|513] "V" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (2,3) [3|513] "V" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (2,3) [3|513] "V" ECU
            """);
        var log = Path.Combine(root, "independent." + (csv ? "csv" : "asc"));
        await File.WriteAllTextAsync(log, csv ? "0.99,100,1,00,1,Rx\n0.995,101,1,01,2,Tx\n0.997,102,1,01,1,Rx\n1,100,1,01,1,Rx\n1.01,101,1,01,2,Tx\n1.02,101,1,00,2,Tx\n1.03,100,1,00,1,Rx\n"
            : "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 2 101 Tx d 1 01\n0.997 1 102 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 2 101 Tx d 1 01\n1.02 2 101 Tx d 1 00\n1.03 1 100 Rx d 1 00\n");
        var a = new TestSignalCondition { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", "V"), Value = TestOperand.Numeric(5) };
        var b = new TestSignalCondition { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", "V"), Value = TestOperand.Numeric(5) };
        var p = new TestSignalCondition { Signal = new(0x102, CanFrameFormat.Standard, null, "Gate", "P", "V"), Value = TestOperand.Numeric(5) };
        var definition = new TestCaseDefinition { Name = "Independent mixed closed endpoint", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = Enum.GetValues<TestAssertionMode>().Select(mode => new TestRuleDefinition { Name = mode.ToString(), Trigger = a, Target = b, Preconditions = [p], AssertionMode = mode,
                ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(20) : null,
                ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
                RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
                ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null }).ToArray() };
        var template = csv ? new CsvTemplate("Independent mixed", CsvFileEncoding.Utf8, ",", 0, new(1, 2, 3, 4, Channel: 5, Direction: 6),
            CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes) : null;
        ProtocolTestWindowTests.LoadStylesAndLanguage(csv);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(dbc); window.SetInput(log, template);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed)); Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(4)); Assert.That(saved.RetainedAuditCount, Is.Zero);
            var completion = await File.ReadAllBytesAsync(Path.Combine(saved.DirectoryPath, "completion.json"));
            CheckRowsAndView();
            var artifacts = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-15"); Directory.CreateDirectory(artifacts);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(artifacts, "mixed-" + (csv ? "csv-en" : "asc-zh") + ".png"));
            await window.OpenResultsAsync(saved.DirectoryPath);
            Assert.That(window.Workspace.Results!.RunId, Is.EqualTo(saved.Summary.RunId)); Assert.That(window.Workspace.LastRun, Is.Null);
            Assert.That(await File.ReadAllBytesAsync(Path.Combine(saved.DirectoryPath, "completion.json")), Is.EqualTo(completion));
            window.SetDefinition(new() { Name = "Unrelated unsaved editor" }); Assert.That(window.Workspace.Database, Is.Null);
            LocalizationRuntime.ChangeLanguage(csv ? AppLanguage.SimplifiedChinese : AppLanguage.English);
            CheckRowsAndView();

            void CheckRowsAndView()
            {
                var rows = window.DisplayedAssertions; Assert.That(rows.Count, Is.EqualTo(4));
                foreach (var mode in Enum.GetValues<TestAssertionMode>())
                {
                    var index = Enumerable.Range(0, rows.Count).Single(i => rows[i].AssertionMode == mode); var row = rows[index];
                    var passed = mode is TestAssertionMode.ImmediateState or TestAssertionMode.TimedResponse;
                    var observation = mode == TestAssertionMode.ImmediateState ? 1m : mode == TestAssertionMode.TimedResponse ? 1.01m : 1.02m;
                    var targetIndex = mode == TestAssertionMode.ImmediateState ? 1 : mode == TestAssertionMode.TimedResponse ? 4 : 5;
                    Assert.That(row.RuleId, Is.EqualTo(definition.Rules.Single(r => r.AssertionMode == mode).Id));
                    Assert.That(row.Verdict, Is.EqualTo(passed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
                    Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.ObservationSeconds, Is.EqualTo(observation));
                    Assert.That(row.Target!.NumericValue, Is.EqualTo(passed ? 5m : 3m));
                    Assert.That(row.Target.Source.FirstLine, Is.EqualTo(targetIndex + (csv ? 1 : 2)));
                    Assert.That(row.TriggerSource.FirstLine, Is.EqualTo(csv ? 4 : 5));
                    var grid = (DataGrid)window.FindName("InstanceGrid"); grid.SelectedIndex = -1; grid.SelectedIndex = index;
                    var text = ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText"));
                    Assert.That(text, Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": " + (passed ? "5" : "3")));
                    Assert.That(text, Does.Contain(ProtocolTestUi.Text("Test.ObservationSeconds") + ": " + observation.ToString(CultureInfo.CurrentCulture)));
                    Assert.That(text, Does.Contain(Path.GetFileName(log) + " : " + row.Target.Source.FirstLine));
                    Assert.That(text, Does.Contain(ProtocolTestUi.Text("Test.InstanceVerdict." + row.Verdict)));
                    Assert.That(((ComboBox)window.FindName("SourceBox")).Items.Count, Is.GreaterThanOrEqualTo(3));
                }
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); Directory.Delete(root, true); }
    });
}
