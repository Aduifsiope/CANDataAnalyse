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
public sealed class ProtocolResultLoadingTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void CancellationAtCompletionPublicationIsRememberedUntilLoadingStarts(bool csv) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "result-loading-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "independent.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var log = Path.Combine(root, csv ? "independent.csv" : "independent.asc");
        await File.WriteAllTextAsync(log, csv ? "0.99,100,1,00\n0.995,101,1,01\n1,100,1,01\n"
            : "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n");
        var definition = new TestCaseDefinition { Name = "Completion/load boundary", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [new() { Name = "A enters and B equals one",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) } }] };
        ProtocolTestWorkspaceModel? workspace = null; var canceledBeforeLoading = false;
        workspace = new(document: new(revisions: new(Path.Combine(root, "drafts"))), runObserver: new Observer(value =>
        {
            if (value.Stage != ProtocolRunStage.Finished) return;
            canceledBeforeLoading = !workspace!.IsLoadingResults && workspace.LastRun is null;
            workspace.Cancel();
        }));
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = new ProtocolTestWindow(workspace);
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(dbc);
            var template = csv ? new CsvTemplate("Independent", CsvFileEncoding.Utf8, ",", 0, new(1, 2, 3, 4), CsvTimestampFormat.RelativeNumber,
                CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes) : null;
            window.SetInput(log, template); await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(canceledBeforeLoading, Is.True); Assert.That(workspace.ResultsLoadCanceled, Is.True);
            Assert.That(workspace.IsRunning, Is.False); Assert.That(workspace.IsLoadingResults, Is.False); Assert.That(workspace.Results, Is.Null);
            Assert.That(saved.IsFinalized, Is.True); Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass)); Assert.That(saved.RetainedAssertionCount, Is.EqualTo(1));
            Assert.That(workspace.Document.StorageWarning, Is.Null);
            Assert.That(window.DisplayedAssertions, Is.Empty);
            var screenshots = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-13"); Directory.CreateDirectory(screenshots);
            ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(screenshots, "result-load-canceled-" + (csv ? "csv" : "asc") + "-zh.png"));
            LocalizationRuntime.ChangeLanguage(AppLanguage.English);
            Assert.That(((TextBlock)window.FindName("ResultSummaryText")).Text, Is.EqualTo("Run saved; result loading canceled."));
            Assert.That(((TextBlock)window.FindName("ProgressText")).Text, Is.EqualTo("Run saved; result loading canceled."));
            ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(screenshots, "result-load-canceled-" + (csv ? "csv" : "asc") + "-en.png"));
            Assert.That(((ComboBox)window.FindName("ResultRuleBox")).Text, Is.EqualTo(ProtocolTestUi.Text("Test.AllRules")));
            Assert.That(((ComboBox)window.FindName("ResultKindBox")).Text, Is.EqualTo(ProtocolTestUi.Text("Test.Instances")));
            Assert.That(((ComboBox)window.FindName("ResultStateBox")).Text, Is.EqualTo(ProtocolTestUi.Text("Test.AllStates")));
            await workspace.OpenResultsAsync(saved.DirectoryPath); Assert.That(workspace.ResultsLoadCanceled, Is.False);
            var row = (await workspace.Results!.ReadAssertionsPageAsync(0, 1)).Entries.Single();
            Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.TriggerSource.FirstLine, Is.EqualTo(csv ? 3 : 4));
            Assert.That(row.Target!.NumericValue, Is.EqualTo(1m)); Assert.That(row.Target.Source.FirstLine, Is.EqualTo(csv ? 2 : 3));
            Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass)); Assert.That(workspace.Results.Summary!.RunId, Is.EqualTo(saved.Summary.RunId));
        }
        finally
        {
            await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); Directory.Delete(root, true);
        }
    });
    private sealed class Observer(Action<ProtocolRunProgress> report) : IProgress<ProtocolRunProgress>
    { public void Report(ProtocolRunProgress value) => report(value); }
}
