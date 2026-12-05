using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionInteractionTests
{
    [TearDown]
    public void RestoreLanguage() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        if (LocalizationRuntime.IsInitialized) LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese);
        return Task.CompletedTask;
    });
    private static TestCaseDefinition Definition()
    {
        TestInjectionDefinition Item(string name, uint id)
        {
            var first = new TestInjectionStep { ParameterId = 0x0301, Value = new() { RawBytes = [0, 0, 0, 0] } };
            var second = first with { Id = Guid.NewGuid(), DelayAfterPreviousMilliseconds = TestOperand.Numeric(200) };
            var condition = new TestSignalCondition { Signal = new(id, CanFrameFormat.Standard, null, "Status", name, ""), Value = TestOperand.Numeric(1) };
            return new() { Name = name, Preparation = [first with { Id = Guid.NewGuid() }], PreparationConditions = [condition], Steps = [first, second],
                Response = new() { TriggerStepId = first.Id, Target = condition, ResponseMilliseconds = TestOperand.Numeric(3000) } };
        }
        return new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Interaction", InjectionSuite = new() { Tests = [Item("ChargeMos", 0x201), Item("Current", 0x101)] } };
    }
    private static DataGrid Table(BmsInjectionExecutionView view) => (DataGrid)view.FindName("ExecutionStepList");
    private static ListBox Cases(BmsInjectionExecutionView view) => InjectionCaseRunButtonTests.Cases(view);
    private static string Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)?.ToString() ?? "";

    [Test]
    public void DisabledAndDuplicateCasesCannotRunFromTheSelectedRow() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = Definition(); var tests = definition.InjectionSuite!.Tests;
        var view = new BmsInjectionExecutionView(); var calls = new List<Guid>(); view.RunRequested += calls.Add;
        view.SetDefinition(definition with { InjectionSuite = definition.InjectionSuite with { Tests = [tests[0] with { Enabled = false }, tests[1]] } });
        view.SetRunAvailability(true);
        var window = new Window { Content = view, Width = 980, Height = 650 };
        try
        {
            window.Show(); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var cases = Cases(view); var disabled = InjectionCaseRunButtonTests.RowButton(cases, 0);
            Assert.That(disabled.Visibility, Is.EqualTo(Visibility.Visible)); Assert.That(disabled.IsEnabled, Is.False);
            disabled.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.That(calls, Is.Empty);
            cases.SelectedIndex = 1;
            Assert.That(InjectionCaseRunButtonTests.RowButton(cases, 1).IsEnabled, Is.True);
            view.SetDefinition(definition with { InjectionSuite = definition.InjectionSuite with { Tests = [tests[0], tests[1] with { Id = tests[0].Id }] } });
            for (var selected = 0; selected < 2; selected++)
            {
                cases.SelectedIndex = selected;
                for (var index = 0; index < 2; index++)
                {
                    var button = InjectionCaseRunButtonTests.RowButton(cases, index);
                    Assert.That(button.Visibility, Is.EqualTo(index == selected ? Visibility.Visible : Visibility.Hidden));
                    Assert.That(button.IsEnabled, Is.False); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }
            Assert.That(calls, Is.Empty);
        }
        finally { window.Close(); }
    });

    [Test]
    public void AllActionsChecksAndIntervalsExistBeforeRunning() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var view = new BmsInjectionExecutionView(); view.SetDefinition(Definition());
        var names = Table(view).Items.Cast<object>().Select(row => Property(row, "Name")).ToArray();
        Assert.That(names.Length, Is.EqualTo(6));
        Assert.That(names.Count(name => name.Contains("正式响应检查")), Is.EqualTo(1));
        Assert.That(names.Any(name => name.Contains("间隔")), Is.True);
        return Task.CompletedTask;
    });

    [Test]
    public void ExecutionCaseListIsWiderResizableFilterableAndShowsEnabledState() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = Definition(); var tests = definition.InjectionSuite!.Tests;
        var view = new BmsInjectionExecutionView();
        view.SetDefinition(definition with { InjectionSuite = definition.InjectionSuite with
        { Tests = [tests[0], tests[1] with { Enabled = false }] } });
        var window = new Window { Content = view, Width = 1100, Height = 700 };
        try
        {
            window.Show(); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var list = Cases(view);
            Assert.That(list.ActualWidth, Is.GreaterThanOrEqualTo(270));
            var splitter = (GridSplitter)view.FindName("ExecutionCaseSplitter");
            Assert.That(splitter.ResizeDirection, Is.EqualTo(GridResizeDirection.Columns));
            Assert.That(list.Items.Count, Is.EqualTo(2));
            Assert.That(Property(list.Items[0], "EnabledText"), Is.EqualTo(ProtocolTestUi.Text("Injection.View.EnabledBadge")));
            Assert.That(Property(list.Items[1], "EnabledText"), Is.EqualTo(ProtocolTestUi.Text("Injection.View.DisabledBadge")));
            Assert.That(Property(list.Items[0], "ExecutionStatusVisibility"), Is.EqualTo(nameof(Visibility.Visible)));
            Assert.That(Property(list.Items[1], "ExecutionStatusVisibility"), Is.EqualTo(nameof(Visibility.Hidden)));
            Assert.That(Property(list.Items[1], "ExecutionNoteVisibility"), Is.EqualTo(nameof(Visibility.Collapsed)));
            list.UpdateLayout();
            var firstItem = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var secondItem = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.That(secondItem.ActualHeight, Is.EqualTo(firstItem.ActualHeight).Within(1),
                "Enabled state alone must not change the case row height.");
            Assert.That(Visuals(firstItem).OfType<CheckBox>(), Is.Empty);
            Assert.That(Visuals(secondItem).OfType<CheckBox>(), Is.Empty);

            var filter = (CheckBox)view.FindName("ExecutionCaseVisibilityButton");
            Assert.That(filter.Content, Is.EqualTo(ProtocolTestUi.Text("Injection.View.ShowDisabled")));
            Assert.That(filter.IsChecked, Is.True);
            Assert.That(filter.Style, Is.SameAs(view.FindResource("ToggleSwitchCheckBoxStyle")));
            filter.IsChecked = false;
            Assert.That(list.Items.Count, Is.EqualTo(1));
            Assert.That(view.SelectedTestId, Is.EqualTo(tests[0].Id));
            filter.IsChecked = true;
            Assert.That(list.Items.Count, Is.EqualTo(2));
        }
        finally { window.Close(); }
    });

    [Test]
    public void ManualCaseAndRowSelectionIsNotOverwrittenByProgress() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var definition = Definition(); var first = definition.InjectionSuite!.Tests[0];
        var view = new BmsInjectionExecutionView(); view.SetDefinition(definition);
        var progress = new BmsInjectionSuiteProgressSnapshot(BmsInjectionRunStage.CheckingResponse, first.Id, null, 0, 2, [],
            new(first.Id, first.Response!.TriggerStepId, BmsInjectionResponseState.Pending, "INJECTION_RESPONSE_PENDING"), []);
        view.Refresh(progress, null); Cases(view).SelectedIndex = 1;
        Table(view).SelectedIndex = 3; view.Refresh(progress, null);
        Assert.That(view.SelectedTestId, Is.EqualTo(definition.InjectionSuite.Tests[1].Id));
        Assert.That(Table(view).SelectedIndex, Is.EqualTo(3)); Assert.That(view.IsFollowingCurrent, Is.False);
        Assert.That(view.TargetText, Does.Contain("Current")); Assert.That(view.TargetText, Does.Not.Contain("ChargeMos"));
        var button = Descendants(view).OfType<Button>().Single(button => Equals(button.Content, BmsInjectionPresentation.Text("Locate")));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(view.IsFollowingCurrent, Is.True); Assert.That(view.SelectedTestId, Is.EqualTo(first.Id));
        Assert.That(Property(Table(view).SelectedItem, "Name"), Does.Contain(BmsInjectionPresentation.Text("ResponseCheck")));
        return Task.CompletedTask;
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Descendants(child)) yield return item;
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var item in Visuals(System.Windows.Media.VisualTreeHelper.GetChild(root, index))) yield return item;
    }

    [TestCase(false, 1420, 900)]
    [TestCase(true, 980, 650)]
    public void ClockFaultExplainsTheCauseWithoutPresentingABusinessViolation(bool english, int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var definition = Definition(); var first = definition.InjectionSuite!.Tests[0];
        var view = new BmsInjectionExecutionView(); view.SetDefinition(definition);
        var code = "INJECTION_DEVICE_TIME_STALLED";
        var response = new BmsInjectionResponseSnapshot(first.Id, first.Response!.TriggerStepId, BmsInjectionResponseState.Indeterminate, code,
            ContextError: code);
        var item = new BmsInjectionItemExecution(first.Id, BmsInjectionSuiteEnd.ObservationFailed, code, [], response);
        var run = new StoredBmsInjectionRun("D:\\Results\\run", Guid.NewGuid(), new(BmsInjectionSuiteEnd.ObservationFailed, [item]), true, null);
        view.Refresh(null, run);
        Assert.That(view.VerdictText, Is.EqualTo(BmsInjectionPresentation.Text("Faulted")));
        Assert.That(view.SelectedReasonText, Does.Contain(BmsInjectionPresentation.Reason(code)));
        Assert.That(view.SelectedReasonText, Does.Not.Contain(code));
        Assert.That(view.TechnicalText.Split(code).Length - 1, Is.EqualTo(1));
        Assert.That(Property(Cases(view).Items[1], "Status"), Is.EqualTo(BmsInjectionPresentation.Text("NotRun")));
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(definition);
            window.InjectionExecution!.Refresh(null, run);
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-workspace"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, english ? "fault-en-980.png" : "fault-zh-1420.png"));
            Assert.That(window.InjectionExecution.StepsHeight, Is.GreaterThan(120));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void OpeningAPortableCaseAutoLoadsItsDbcInTheActualWindow() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "case-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var window = new ProtocolTestWindow();
        try
        {
            var dbc = Path.Combine(root, "BMS.dbc"); await File.WriteAllTextAsync(dbc, "BO_ 513 Status: 1 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
            window.SetDefinition(Definition()); await window.LoadDbcAsync(dbc);
            var path = Path.Combine(root, "case.cantest.json"); await window.SaveDocumentAsync(path); File.Delete(dbc);
            window.SetDefinition(Definition()); await window.OpenCaseFileAsync(path);
            Assert.That(window.Workspace.Database, Is.Not.Null); Assert.That(window.Workspace.BoundDbcError, Is.Null);
            Assert.That(window.Workspace.Document.IsDirty, Is.False);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });
}
