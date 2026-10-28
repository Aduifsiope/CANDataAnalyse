using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolWorkspaceUsabilityTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void OpenButtonShowsTheSearchableLibraryAndOpensTheSelectedCase(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); var library = new ProtocolCaseLibrary(root); await library.EnsureDirectoryAsync();
        var selectedPath = Path.Combine(library.Root, "sample.cantest.json");
        await new TestCaseFileStore().SaveAsync(selectedPath, new() { Name = "Selected case", UserVersion = "2.0" });
        await File.WriteAllTextAsync(Path.Combine(library.Root, "broken.cantest.json"), "broken");
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var window = CreateWindow(root, library); window.Show();
        var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = window.Dispatcher.BeginInvoke(async () =>
        {
            ProtocolCaseLibraryWindow? picker = null;
            try
            {
                picker = window.OwnedWindows.OfType<ProtocolCaseLibraryWindow>().Single(); await picker.RefreshAsync();
                Assert.That(picker.CaseGrid.Items.Count, Is.EqualTo(2));
                var open = ((DockPanel)picker.Content).Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).Single(b => b.IsDefault);
                picker.CaseGrid.SelectedItem = picker.CaseGrid.Items.Cast<ProtocolCaseEntry>().Single(e => e.Problem is not null);
                Assert.That(open.IsEnabled, Is.False);
                picker.SearchBox.Text = "selected"; Assert.That(picker.CaseGrid.Items.Count, Is.EqualTo(1)); Assert.That(open.IsEnabled, Is.True);
                var output = Artifacts();
                ProtocolTestWindowTests.Render(picker, 1000, 620, Path.Combine(output, english ? "case-library-en.png" : "case-library-zh.png"));
                open.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); selected.TrySetResult();
            }
            catch (Exception exception) { selected.TrySetException(exception); picker?.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        try
        {
            ((Button)window.FindName("OpenCaseButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await selected.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Until(() => window.Workspace.Document.FilePath == selectedPath && ((Button)window.FindName("OpenCaseButton")).IsEnabled);
            Assert.That(window.Workspace.Document.Definition.Name, Is.EqualTo("Selected case"));
            Assert.That(window.Workspace.Document.Definition.UserVersion, Is.EqualTo("2.0"));
            Assert.That(window.Workspace.Database, Is.Null); Assert.That(window.Workspace.LogPath, Is.Null);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [TestCase("pair")]
    [TestCase("asc-first")]
    [TestCase("dbc-first")]
    [TestCase("csv")]
    public void DraggedInputsUseTheRealParserAndPreserveThePhysicalEvidence(string order) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); var input = await SyntheticInput(root, order == "csv");
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = CreateWindow(root);
        try
        {
            window.SetDefinition(input.Definition); Assert.That(window.AllowDrop, Is.True);
            Assert.That(window.CanAcceptInputFiles([input.Dbc, input.Log]), Is.True);
            if (order == "asc-first") { await window.ImportDroppedFilesAsync([input.Log]); await window.ImportDroppedFilesAsync([input.Dbc]); }
            else if (order == "dbc-first") { await window.ImportDroppedFilesAsync([input.Dbc]); await window.ImportDroppedFilesAsync([input.Log]); }
            else await window.ImportDroppedFilesAsync([input.Log, input.Dbc]);
            Assert.That(window.Workspace.DbcPath, Is.EqualTo(input.Dbc)); Assert.That(window.Workspace.LogPath, Is.EqualTo(input.Log));
            Assert.That(window.Workspace.LastRun, Is.Null, "Dropping inputs must not execute anything.");
            if (order == "csv")
            {
                Assert.That(window.Workspace.CsvTemplate, Is.Null);
                window.SetInput(input.Log, new CsvTemplate("Synthetic", CsvFileEncoding.Utf8, ",", 0, new(1, 2, 3, 4), CsvTimestampFormat.RelativeNumber,
                    CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes));
            }
            await window.SaveDocumentAsync();
            var run = await window.RunTestsAsync(Path.Combine(root, "result"));
            Assert.That(run.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed)); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            var row = window.DisplayedAssertions.Single(); Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.ObservationSeconds, Is.EqualTo(1m));
            Assert.That(row.Target!.NumericValue, Is.EqualTo(13)); Assert.That(row.Target.EnumRawValue, Is.EqualTo(5));
            Assert.That(row.Target.Source.FirstLine, Is.EqualTo(order == "csv" ? 2 : 3)); Assert.That(row.Target.AgeMilliseconds, Is.Zero);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [TestCase("duplicate-dbc")]
    [TestCase("duplicate-log")]
    [TestCase("unsupported")]
    [TestCase("missing")]
    public void RejectedDropsDoNotPartiallyReplaceCurrentInputs(string reason) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); var input = await SyntheticInput(root, false);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = CreateWindow(root);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            var definition = TestCaseSerializer.Serialize(window.Workspace.Document.Definition);
            var paths = reason switch
            {
                "duplicate-dbc" => new[] { input.Dbc, input.Dbc }, "duplicate-log" => [input.Log, input.Log],
                "unsupported" => [input.Dbc, Path.Combine(root, "readme.txt")], _ => [input.Dbc, Path.Combine(root, "missing.asc")]
            };
            if (reason != "missing") Assert.That(window.CanAcceptInputFiles(paths), Is.False);
            await window.ImportDroppedFilesAsync(paths);
            Assert.That(window.Workspace.DbcPath, Is.EqualTo(input.Dbc)); Assert.That(window.Workspace.LogPath, Is.EqualTo(input.Log));
            Assert.That(TestCaseSerializer.Serialize(window.Workspace.Document.Definition), Is.EqualTo(definition));
            Assert.That(window.Workspace.LastRun, Is.Null);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void HelpButtonExplainsAllParameterGroupsWithoutEditingTheCase(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = CreateWindow(root); window.Show();
        try
        {
            var before = TestCaseSerializer.Serialize(window.Workspace.Document.Definition);
            ((Button)window.FindName("ProtocolHelpButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var help = window.OwnedWindows.OfType<ProtocolTestHelpWindow>().Single();
            foreach (var topic in ProtocolTestHelpWindow.Topics)
            { Assert.That(topic.Title, Does.Not.Contain("[Missing")); Assert.That(topic.Body.Length, Is.GreaterThan(200)); }
            help.SelectTopic("conditions"); Assert.That(help.VisibleText, Does.Contain("factor=2")); Assert.That(help.VisibleText, Does.Contain("100 ms"));
            help.SelectTopic("assertions"); Assert.That(help.VisibleText, Does.Contain(english ? "endpoint" : "结束点"));
            await help.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            ProtocolTestWindowTests.Render(help, 1050, 760, Path.Combine(Artifacts(), english ? "parameter-help-en.png" : "parameter-help-zh.png"));
            help.SearchBox.Text = "HoldMilliseconds";
            Assert.That(help.TopicList.Items.Cast<ProtocolHelpTopic>().Select(topic => topic.Id), Is.EquivalentTo(new[] { "trigger", "fields" }));
            ((Button)window.FindName("ProtocolHelpButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.That(window.OwnedWindows.OfType<ProtocolTestHelpWindow>().Count(), Is.EqualTo(1));
            help.SearchBox.Text = ""; LocalizationRuntime.ChangeLanguage(english ? AppLanguage.SimplifiedChinese : AppLanguage.English);
            help.SelectTopic("parameters"); Assert.That(help.VisibleText, Does.Contain(english ? "默认值" : "Defaults"));
            Assert.That(TestCaseSerializer.Serialize(window.Workspace.Document.Definition), Is.EqualTo(before));
            Assert.That(window.Workspace.LastRun, Is.Null); help.Close();
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    private static ProtocolTestWindow CreateWindow(string root, ProtocolCaseLibrary? library = null) => new(
        new(document: new(revisions: new(Path.Combine(root, "drafts")))), library ?? new(root));
    private static string NewRoot()
    { var root = Path.Combine(Path.GetTempPath(), "protocol-usability-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); return root; }
    private static string Artifacts()
    { var path = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-18"); Directory.CreateDirectory(path); return path; }
    private static async Task Until(Func<bool> predicate)
    { var limit = DateTime.UtcNow.AddSeconds(10); while (!predicate()) { Assert.That(DateTime.UtcNow, Is.LessThan(limit)); await Task.Delay(10); } }
    private static async Task<(string Dbc, string Log, TestCaseDefinition Definition)> SyntheticInput(string root, bool csv)
    {
        var dbc = Path.Combine(root, "packed.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Packed: 8 ECU\n SG_ A : 0|8@1+ (2,3) [3|513] \"V\" ECU\n SG_ B : 8|8@1+ (2,3) [3|513] \"V\" ECU\n");
        var log = Path.Combine(root, csv ? "input.CSV" : "input.ASC");
        await File.WriteAllTextAsync(log, csv ? "0.99,100,2,00 05\n1,100,2,01 05\n" : "base hex timestamps absolute\n0.99 2 100 Tx d 2 00 05\n1 2 100 Tx d 2 01 05\n");
        return (dbc, log, new() { Name = "Imported physical evidence", Rules = [new() { Name = "Immediate", Trigger = new()
            { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", "A", "V"), Value = TestOperand.Numeric(5) }, Target = new()
            { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", "B", "V"), Value = TestOperand.Numeric(13) } }] });
    }
}
