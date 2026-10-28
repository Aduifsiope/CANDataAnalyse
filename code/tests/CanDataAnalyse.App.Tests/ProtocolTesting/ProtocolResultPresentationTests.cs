using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolResultPresentationTests
{
    private string root = null!;
    [SetUp] public void SetUp() => Directory.CreateDirectory(root = Path.Combine(Path.GetTempPath(), "protocol-presentation-" + Guid.NewGuid().ToString("N")));
    [TearDown] public void TearDown() => Directory.Delete(root, true);

    [TestCase(false)]
    [TestCase(true)]
    public void OpeningACasePreservesSelectedInputsAndTemplate(bool csv) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var (window, dbc, log, path) = await Create(csv);
        try
        {
            var template = window.Workspace.CsvTemplate;
            await window.OpenCaseFileAsync(path);
            Assert.That(window.Workspace.LogPath, Is.EqualTo(log), "Opening rules must not silently unload the selected log.");
            Assert.That(window.Workspace.DbcPath, Is.EqualTo(dbc));
            Assert.That(window.Workspace.CsvTemplate, Is.SameAs(template));
            Assert.That(await window.Workspace.ValidateAsync(), Is.Empty);
            Assert.That(((TextBlock)window.FindName("LogText")).Text, Is.EqualTo(Path.GetFileName(log)));
            var run = await window.RunTestsAsync(Path.Combine(root, "retained-run"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void OpeningADifferentlyBoundCaseKeepsInputsButShowsABlockingBindingWarning() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var (window, dbc, log, _) = await Create(false);
        try
        {
            var definition = window.Workspace.Document.Definition with { Dbc = new("other.dbc", new string('0', 64)) };
            var other = Path.Combine(root, "other.cantest.json");
            await File.WriteAllBytesAsync(other, TestCaseSerializer.Serialize(definition));
            await window.OpenCaseFileAsync(other);
            Assert.That(window.Workspace.LogPath, Is.EqualTo(log)); Assert.That(window.Workspace.DbcPath, Is.EqualTo(dbc));
            Assert.That(window.Workspace.Document.Definition.Dbc!.Sha256, Is.EqualTo(new string('0', 64)), "Do not silently rebind the imported case.");
            var banner = window.FindName("InputNotice") as FrameworkElement;
            Assert.That(banner, Is.Not.Null); Assert.That(banner!.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((TextBlock)window.FindName("InputNoticeText")).Text, Does.Contain(ProtocolTestUi.Text("Test.Input.DbcMismatch")));
            Assert.That(await window.Workspace.ValidateAsync(), Is.Not.Empty);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase("zh-CN")]
    [TestCase("en-US")]
    public void RepeatedTriggersHaveSeparateRichEvidenceAndAFixedRedFailureVerdict(string language) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(language == "en-US");
        var (window, _, _, _) = await Create(false);
        try
        {
            window.Show();
            var saved = await window.RunTestsAsync(Path.Combine(root, "rich-run"));
            Assert.That(window.DisplayedAssertions, Has.Count.EqualTo(2));
            var grid = (DataGrid)window.FindName("InstanceGrid");
            Assert.That(grid.Columns.Select(c => c.Header?.ToString()), Does.Contain(ProtocolTestUi.Text("Test.RuleName")));
            Assert.That(window.FindName("EvidenceText"), Is.InstanceOf<RichTextBox>(), "Evidence must not be a plain text wall.");
            var evidence = (RichTextBox)window.FindName("EvidenceText");
            var first = Text(evidence);
            Assert.That(evidence.Document.Blocks.OfType<Paragraph>().Any(p => p.FontWeight == FontWeights.Bold), Is.True);
            Assert.That(evidence.Document.Blocks.OfType<Table>().Any(), Is.True, "Evidence fields must have an aligned layout.");
            Assert.That(first, Does.Contain("#1")); Assert.That(first, Does.Contain("0x100 / Condition / A"));
            Assert.That(first, Does.Contain("0x101 / Target / B")); Assert.That(first, Does.Contain("input.asc"));
            Assert.That(first, Does.Not.Contain(root), "Evidence should show basenames; full paths remain in source references.");
            grid.SelectedIndex = 1;
            var second = Text(evidence);
            Assert.That(second, Does.Contain("#2")); Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(second, Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": 11"));
            var verdict = window.FindName("RunVerdictText") as TextBlock;
            Assert.That(verdict, Is.Not.Null); Assert.That(verdict!.Text, Does.Contain(ProtocolTestUi.Text("Test.RunVerdict.Fail")));
            Assert.That(((SolidColorBrush)verdict.Foreground).Color, Is.EqualTo(Colors.Firebrick));
            Assert.That(verdict.FontWeight, Is.EqualTo(FontWeights.Bold));
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-result-ui"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(output, "results-" + language + ".png"));
            AssertValuePlacement();
            window.Width = 980; window.Height = 650;
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(output, "results-min-" + language + ".png"));
            AssertValuePlacement();
            Assert.That(grid.ActualHeight, Is.GreaterThanOrEqualTo(100));
            Assert.That(evidence.ActualWidth, Is.GreaterThanOrEqualTo(300));
            Assert.That(evidence.TranslatePoint(new Point(evidence.ActualWidth, 0), (UIElement)window.Content).X, Is.LessThanOrEqualTo(980));
            await window.OpenResultsAsync(saved.DirectoryPath);
            grid.SelectedIndex = 1;
            Assert.That(Text(evidence), Is.EqualTo(second), "Reopened frozen results must show the same evidence.");
            void AssertValuePlacement()
            {
                var table = evidence.Document.Blocks.OfType<Table>().First();
                var value = table.RowGroups[0].Rows[0].Cells[1].Blocks.FirstBlock!.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                Assert.That(value.Left, Is.LessThan(evidence.ActualWidth - 100), "The value must not be squeezed into the viewport's right edge.");
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [Test]
    public void MissingDbcReferenceIsNotPresentedAsALoadedDbc() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var (window, _, _, path) = await Create(false);
        try
        {
            window.SetDefinition(new()); await window.OpenCaseFileAsync(path);
            Assert.That(window.Workspace.Database, Is.Null);
            Assert.That(((TextBlock)window.FindName("DbcText")).Text, Is.EqualTo(ProtocolTestUi.Format("Test.Input.UnloadedDbc", "input.dbc")));
            Assert.That(((TextBlock)window.FindName("InputNoticeText")).Text, Does.Contain(ProtocolTestUi.Text("Test.Input.DbcRequired")));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void MissingLogOrCsvTemplateIsProminentBeforeTheRunDialog(bool missingTemplate) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var (window, _, log, _) = await Create(missingTemplate);
        try
        {
            if (missingTemplate) window.SetInput(log);
            else
            {
                window.SetDefinition(window.Workspace.Document.Definition);
                await window.LoadDbcAsync(Path.Combine(root, "input.dbc"));
                await window.SaveDocumentAsync(Path.Combine(root, "no-input.cantest.json"));
            }
            var banner = window.FindName("InputNotice") as FrameworkElement;
            Assert.That(banner, Is.Not.Null); Assert.That(banner!.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((TextBlock)window.FindName("InputNoticeText")).Text,
                Does.Contain(ProtocolTestUi.Text(missingTemplate ? "Test.Input.TemplateRequired" : "Test.Input.LogRequired")));
            ((Button)window.FindName("RunCaseButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.That(window.Workspace.IsRunning, Is.False);
            Assert.That(((SolidColorBrush)((TextBlock)window.FindName("InputNoticeText")).Foreground).Color, Is.EqualTo(Colors.Firebrick));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    internal static string Text(RichTextBox box) => System.Text.RegularExpressions.Regex.Replace(
        new TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text, @":\s+", ": ");

    private async Task<(ProtocolTestWindow Window, string Dbc, string Log, string Case)> Create(bool csv)
    {
        var dbc = Path.Combine(root, "input.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 8 ECU\n SG_ B : 0|8@1+ (2,3) [3|513] \"V\" ECU\n");
        var log = Path.Combine(root, csv ? "input.csv" : "input.asc");
        await File.WriteAllTextAsync(log, csv ? "Time,ID,DLC,Data\n0.99,100,1,00\n0.995,101,1,05\n1,100,1,01\n1.01,100,1,00\n1.015,101,1,04\n1.02,100,1,01\n" :
            "date Thu Oct 15 12:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 05\n1 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.015 1 101 Rx d 1 04\n1.02 1 100 Rx d 1 01\n");
        var definition = new TestCaseDefinition { Name = "Presentation regression", Rules = [new()
        {
            Name = "Two independent triggers",
            Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", "V"), Value = TestOperand.Numeric(13) }
        }] };
        var window = new ProtocolTestWindow();
        window.SetDefinition(definition); await window.LoadDbcAsync(dbc);
        window.SetInput(log, csv ? new("Synthetic", CsvFileEncoding.Utf8, ",", 1, new(1, 2, 3, 4), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes) : null);
        var path = Path.Combine(root, "case.cantest.json"); await window.SaveDocumentAsync(path);
        return (window, dbc, log, path);
    }
}
