using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionTimingToleranceTests
{
    [Test]
    public void EditingAndRapidlySelectingResponsesKeepsEachDraftAndStableId() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = Definition(400);
        var original = definition.InjectionSuite!.Tests.Single().Responses.Single();
        var editor = new BmsInjectionSuiteEditor(definition, [Choice(200)]);
        var form = (StackPanel)editor.TakeSection(4);
        var table = form.Children.OfType<DataGrid>().Single();
        var toolbar = (Panel)form.Children.OfType<Border>().Single().Child;
        toolbar.Children.OfType<Button>().Single(button => ButtonIcon.GetGlyph(button) == ButtonIcon.Add)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(table.Items.Count, Is.EqualTo(2));
        Assert.That(table.SelectedIndex, Is.EqualTo(1));
        Assert.That(editor.TimingToleranceEditor!.ValueBox.Text, Is.EqualTo("1000"));
        editor.TimingToleranceEditor!.EnabledBox.IsChecked = true;
        editor.TimingToleranceEditor.ValueBox.Text = "125";
        for (var i = 0; i < 20; i++)
        {
            table.SelectedIndex = 0;
            Assert.That(editor.TimingToleranceEditor!.ValueBox.Text, Is.EqualTo("400"));
            table.SelectedIndex = 1;
            Assert.That(editor.TimingToleranceEditor!.ValueBox.Text, Is.EqualTo("125"));
        }
        editor.SelectIssueRow("InjectionSuite.Tests[0].Responses[0].Target.Signal", 4);
        Assert.That(table.SelectedIndex, Is.Zero);
        Assert.That(editor.TryRead(out var edited), Is.True);
        Assert.That(edited!.Tests[0].Responses.Select(check => check.TimingToleranceMilliseconds), Is.EqualTo(new double?[] { 400, 125 }));
        Assert.That(edited.Tests[0].Responses[0].Id, Is.EqualTo(original.Id));
        Assert.That(definition.InjectionSuite.Tests[0].Responses, Has.Count.EqualTo(1));
        return Task.CompletedTask;
    });

    [Test]
    public void FirstNewResponseHasTheSameTimingToleranceDefault() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = Definition(400);
        var suite = definition.InjectionSuite!;
        var editor = new BmsInjectionSuiteEditor(
            definition with { InjectionSuite = suite with { Tests = [suite.Tests[0] with { Responses = [] }] } },
            [Choice(200)]);
        Assert.That(editor.TimingToleranceEditor!.ValueBox.Text, Is.EqualTo("1000"));
        Assert.That(editor.TryRead(out var untouched), Is.True);
        Assert.That(untouched!.Tests[0].Responses, Is.Empty);
        return Task.CompletedTask;
    });

    [Test]
    public void DefaultFollowsTheSelectedMessageCycleButManualValuesRemainUnchanged() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionTimingToleranceEditor(new());
        editor.UpdateDefault(Choice(50)); Assert.That(editor.ValueBox.Text, Is.EqualTo("100"));
        Assert.That(editor.EnabledBox.IsChecked, Is.False); Assert.That(editor.ValueBox.IsEnabled, Is.False);
        editor.EnabledBox.IsChecked = true;
        Assert.That(editor.TryRead(out var automatic), Is.True); Assert.That(automatic, Is.Null);
        editor.UpdateDefault(Choice(200)); Assert.That(editor.ValueBox.Text, Is.EqualTo("400"));
        editor.ValueBox.Text = "125"; editor.UpdateDefault(Choice(10));
        Assert.That(editor.TryRead(out var manual), Is.True); Assert.That(manual, Is.EqualTo(125));
        Assert.That(editor.ValueBox.Text, Is.EqualTo("125"));
        editor.ValueBox.Clear(); editor.UpdateDefault(Choice(null));
        Assert.That(editor.ValueBox.Text, Is.EqualTo("200")); Assert.That(editor.TryRead(out automatic), Is.True); Assert.That(automatic, Is.Null);
        return Task.CompletedTask;
    });

    [TestCase("-1")]
    [TestCase("abc")]
    [TestCase("1e309")]
    public void EnabledToleranceRejectsInvalidValues(string text) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var editor = new BmsInjectionTimingToleranceEditor(new() { UseTimingTolerance = true });
        editor.ValueBox.Text = text; Assert.That(editor.TryRead(out _), Is.False);
        var recovery = new Dictionary<string, string>();
        Assert.That(editor.TryRead(out _, recovery, "timing"), Is.True); Assert.That(recovery["timing"], Is.EqualTo(text));
        return Task.CompletedTask;
    });

    [TestCase(null)]
    [TestCase(0d)]
    [TestCase(400d)]
    public void SuiteEditorPersistsEnabledToleranceAndCanDisableIt(double? tolerance) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = Definition(tolerance); var editor = new BmsInjectionSuiteEditor(definition, [Choice(200)]);
        Assert.That(editor.TimingToleranceEditor!.ValueBox.Text, Is.EqualTo(ProtocolTestUi.Numeric(tolerance ?? 400)));
        Assert.That(editor.TryRead(out var suite), Is.True);
        var saved = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition with { InjectionSuite = suite }));
        Assert.That(saved.InjectionSuite!.Tests[0].Response!.UseTimingTolerance, Is.True);
        Assert.That(saved.InjectionSuite.Tests[0].Response!.TimingToleranceMilliseconds, Is.EqualTo(tolerance));
        var reopened = new BmsInjectionSuiteEditor(saved, [Choice(200)]);
        reopened.TimingToleranceEditor!.EnabledBox.IsChecked = false;
        Assert.That(reopened.TryRead(out suite), Is.True); Assert.That(suite!.Tests[0].Response!.UseTimingTolerance, Is.False);
        return Task.CompletedTask;
    });

    [TestCase(980, 650)]
    [TestCase(1600, 900)]
    public void TimingControlsRemainInsideTheForm(int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var staged = new BmsInjectionSuiteEditor(Definition(400), [Choice(200)]);
        var editor = staged.TimingToleranceEditor!;
        var form = staged.TakeSection(4);
        var window = new Window { Content = form };
        ProtocolTestUi.AttachFallback(window);
        BmsInjectionDesignUi.AttachAuthoringStyles(window);
        try
        {
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-response-timing"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, $"timing-{width}.png"));
            var bounds = editor.TransformToAncestor(form).TransformBounds(new Rect(editor.RenderSize));
            Assert.That(bounds.Left, Is.GreaterThanOrEqualTo(0)); Assert.That(bounds.Right, Is.LessThanOrEqualTo(width));
            Assert.That(editor.ValueBox.ActualWidth, Is.EqualTo(120));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Test]
    public void ExecutionResultShowsTheWindowAndExplainsAnEarlyViolation() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = Definition(400); var test = definition.InjectionSuite!.Tests[0];
        var view = new BmsInjectionExecutionView(); view.SetDefinition(definition);
        var response = new BmsInjectionResponseSnapshot(test.Id, test.Response!.TriggerStepId,
            BmsInjectionResponseState.Violation, "INJECTION_RESPONSE_TOO_EARLY", ConfirmationSeconds: 1m,
            DeadlineSeconds: 6.4m, ObservationSeconds: 5.5m, ResponseMilliseconds: 4500m,
            WindowStartSeconds: 5.6m, ExpectedResponseSeconds: 6m, TimingToleranceMilliseconds: 400m);
        var item = new BmsInjectionItemExecution(test.Id, BmsInjectionSuiteEnd.Completed, "INJECTION_ITEM_COMPLETED", [], response);
        view.Refresh(null, new("D:\\Results", Guid.NewGuid(), new(BmsInjectionSuiteEnd.Completed, [item]), true, null));
        var table = (DataGrid)view.FindName("ExecutionStepList");
        table.SelectedIndex = table.Items.Count - 1;
        Assert.That(view.TargetText, Does.Contain("[4600, 5400] ms"));
        Assert.That(view.TargetText, Does.Contain("4500 ms"));
        Assert.That(view.TargetText, Does.Contain("响应过早"));
        return Task.CompletedTask;
    });

    [Test]
    public void ResponseWindowAndReasonSurviveSavedResultSerialization()
    {
        var snapshot = new BmsInjectionResponseSnapshot(Guid.NewGuid(), Guid.NewGuid(), BmsInjectionResponseState.Violation,
            "INJECTION_RESPONSE_TOO_EARLY", ConfirmationSeconds: 1m, DeadlineSeconds: 6.4m,
            ObservationSeconds: 5.5m, ResponseMilliseconds: 4500m, WindowStartSeconds: 5.6m,
            ExpectedResponseSeconds: 6m, TimingToleranceMilliseconds: 400m);
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot, BmsInjectionResultJson.Options);
        Assert.That(System.Text.Json.JsonSerializer.Deserialize<BmsInjectionResponseSnapshot>(json, BmsInjectionResultJson.Options), Is.EqualTo(snapshot));
    }

    private static ProtocolSignalChoice Choice(double? cycle)
    {
        var signal = new CanSignalDefinition("Fault", 0, 8, SignalByteOrder.Intel, false, 1, 0, 0, 255, "", [], []);
        var message = new CanMessageDefinition(0x100, CanFrameFormat.Standard, "Faults", 8, "BMS", [signal],
            CycleTime: cycle is { } ms ? new(ms, CanMessageCycleSource.MessageAssignment) : null);
        return new(new(0x100, CanFrameFormat.Standard, null, "Faults", "Fault", ""), message, signal);
    }

    private static TestCaseDefinition Definition(double? tolerance)
    {
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        return new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "响应窗口测试", InjectionSuite = new() { Tests = [new()
        {
            Name = "欠压响应", Steps = [step], Response = new() { TriggerStepId = step.Id, UseTimingTolerance = true,
                TimingToleranceMilliseconds = tolerance, ResponseMilliseconds = TestOperand.Numeric(5000),
                Target = new() { Signal = Choice(200).Reference, Value = TestOperand.Numeric(1) } }
        }] } };
    }
}
