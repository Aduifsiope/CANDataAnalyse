using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class GreenwayExampleWindowTests
{
    [Test]
    public async Task TeachingCaseIsTheOnlyCaseListedFromItsPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "greenway-library-" + Guid.NewGuid().ToString("N"));
        var library = new ProtocolCaseLibrary(root); await library.EnsureDirectoryAsync();
        var folder = Path.Combine(library.Root, "Greenway_M24_Example"); Directory.CreateDirectory(folder);
        try
        {
            var source = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets", "protocol-tests", "greenway-m24", "demo");
            foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            var cases = await library.ScanAsync(); Assert.That(cases.Count, Is.EqualTo(1));
            Assert.That(cases[0].Name, Is.EqualTo("Greenway 协议测试 - 综合示例"));
            Assert.That(cases[0].RuleCount, Is.EqualTo(38)); Assert.That(cases[0].Problem, Is.Null);
            var definition = await new TestCaseFileStore().LoadAsync(cases[0].FilePath);
            Assert.That(File.Exists(Path.Combine(folder, definition.Dbc!.RelativePath!)), Is.True);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TeachingExampleRunsAndReopensThroughTheFormalWindow(bool csvAndOverride) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var repository = ProtocolTestWindowTests.RepositoryRoot();
        var source = Path.Combine(repository, "assets", "protocol-tests", "greenway-m24", "demo");
        var root = Path.Combine(Path.GetTempPath(), "greenway-ui-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        using var expected = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "Expected.json")));
        using var positions = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "Frames.json")));
        var lines = positions.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("Key").GetString()!, row => row.GetProperty(csvAndOverride ? "CsvLine" : "AscLine").GetInt64());
        ProtocolTestWindowTests.LoadStylesAndLanguage(csvAndOverride);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))), new(root)); window.Show();
        try
        {
            var path = Path.Combine(root, "Greenway_AllFeatures.cantest.json");
            await window.OpenCaseFileAsync(path); await window.LoadDbcAsync(Path.Combine(root, "Greenway_Matrix_Protocol.dbc"));
            window.SetInput(Path.Combine(root, csvAndOverride ? "Greenway_AllFeatures.csv" : "Greenway_AllFeatures.asc"),
                csvAndOverride ? new CsvTemplateSerializer().Load(Path.Combine(root, "Greenway_AllFeatures.cantemplate")) : null);
            await window.SaveDocumentAsync(); Assert.That(window.Workspace.Validate(), Is.Empty);
            var caseBytes = await File.ReadAllBytesAsync(path);
            var saved = await window.RunTestsAsync(Path.Combine(root, "result"), csvAndOverride ? new Dictionary<string, TestOperand> { ["MinimumVoltage"] = TestOperand.Numeric(59.9) } : null);
            Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(expected.RootElement.GetProperty("ExpectedAssertionCount").GetInt32()));
            Assert.That(saved.RetainedAuditCount, Is.EqualTo(expected.RootElement.GetProperty("ExpectedAuditCount").GetInt32()));
            VerifyRows();
            var currentId = expected.RootElement.GetProperty("Rules").EnumerateArray().Single(rule => rule.GetProperty("Code").GetString() == "10").GetProperty("RuleId").GetGuid();
            var index = Enumerable.Range(0, window.DisplayedAssertions.Count).Single(i => window.DisplayedAssertions[i].RuleId == currentId);
            ((DataGrid)window.FindName("InstanceGrid")).SelectedIndex = index;
            Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")), Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": -5.1"));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var output = Path.Combine(repository, "outputs", "m24-greenway"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(output, csvAndOverride ? "demo-csv-override-en.png" : "demo-asc-default-zh.png"));
            ((DataGrid)window.FindName("SummaryGrid")).SelectedIndex = 0;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (window.DisplayedAssertions.Count != 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.That(window.DisplayedAssertions.Count, Is.EqualTo(2), "Clicking the first rule must isolate its two triggers.");
            ((DataGrid)window.FindName("InstanceGrid")).SelectedIndex = 1;
            Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")), Does.Contain("#2"));
            var newOutput = Path.Combine(repository, "outputs", "m24-result-ui"); Directory.CreateDirectory(newOutput);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(newOutput, csvAndOverride ? "greenway-repeated-en.png" : "greenway-repeated-zh.png"));
            window.Width = 980; window.Height = 650;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(newOutput, csvAndOverride ? "greenway-min-en.png" : "greenway-min-zh.png"));
            Assert.That(((DataGrid)window.FindName("InstanceGrid")).ActualHeight, Is.GreaterThanOrEqualTo(100));
            await window.OpenResultsAsync(saved.DirectoryPath); VerifyRows();
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(caseBytes));
            Assert.That(window.Workspace.Results!.Summary!.Parameters.Single(parameter => parameter.Name == "MinimumVoltage").Source,
                Is.EqualTo(csvAndOverride ? ProtocolRunParameterSource.Override : ProtocolRunParameterSource.Default));

            void VerifyRows()
            {
                Assert.That(window.DisplayedAssertions.Count, Is.EqualTo(40));
                foreach (var rule in expected.RootElement.GetProperty("Rules").EnumerateArray())
                {
                    var id = rule.GetProperty("RuleId").GetGuid(); var code = rule.GetProperty("Code").GetString();
                    var actual = window.DisplayedAssertions.Where(row => row.RuleId == id).OrderBy(row => row.InstanceNumber).ToArray();
                    var wanted = rule.GetProperty("Expected").EnumerateArray().ToArray(); Assert.That(actual.Length, Is.EqualTo(wanted.Length), code);
                    foreach (var (row, item) in actual.Zip(wanted))
                    {
                        var changed = csvAndOverride && code == "32" && item.GetProperty("Trigger").GetDecimal() == 32m;
                        Assert.That(row.Verdict.ToString(), Is.EqualTo(changed ? "Pass" : item.GetProperty("Verdict").GetString()), code);
                        Assert.That(row.ReasonCode, Is.EqualTo(changed ? "IMMEDIATE_TARGET_MATCHED" : item.GetProperty("Reason").GetString()), code);
                        Assert.That(row.TriggerSeconds, Is.EqualTo(item.GetProperty("Trigger").GetDecimal()), code);
                        Assert.That(row.ObservationSeconds, Is.EqualTo(item.GetProperty("Observation").GetDecimal()), code);
                        Assert.That(row.TriggerSource.FirstLine, Is.EqualTo(lines[item.GetProperty("TriggerKey").GetString()!]), code);
                        if (item.GetProperty("TargetKey").GetString() is { } key) Assert.That(row.Target!.Source.FirstLine, Is.EqualTo(lines[key]), code);
                        if (item.GetProperty("Numeric").ValueKind != JsonValueKind.Null) Assert.That(row.Target!.NumericValue, Is.EqualTo(item.GetProperty("Numeric").GetDecimal()), code);
                    }
                }
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); Directory.Delete(root, true); }
    });
}
