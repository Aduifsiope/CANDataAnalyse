using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionParameterPickerTests
{
    [Test]
    public void CatalogUsesEveryProtocolParameterExactlyOnceAndSeparatesSpecialCommands()
    {
        var model = new BmsInjectionParameterPickerModel(false, 0x0101);
        Assert.That(model.ParameterCount, Is.EqualTo(BmsInjectionParameters.All.Count));
        Assert.That(model.ParameterCount, Is.EqualTo(84)); Assert.That(model.CommandCount, Is.EqualTo(2));
        Assert.That(model.Categories.Select(category => category.Count), Is.EqualTo(new[] { 30, 35, 10, 8, 1, 2 }));
        Assert.That(BmsInjectionParameterChoice.All.Select(choice => choice.Id).Distinct().Count(), Is.EqualTo(86));
        foreach (var choice in BmsInjectionParameterChoice.All)
        {
            model.Filter(choice.Identifier);
            Assert.That(model.Candidate?.Id, Is.EqualTo(choice.Id)); Assert.That(model.VisibleParameters, Has.Count.EqualTo(1));
        }
    }

    [TestCase("单体电压 12", 0x010C)]
    [TestCase("0X020A", 0x020A)]
    [TestCase("Temperature10", 0x020A)]
    [TestCase("PMOS 温度 3", 0x020D)]
    [TestCase("主充电 MOS 5", 0x0214)]
    [TestCase("MainDischargeMosTemperature1", 0x0215)]
    [TestCase("充电阻断 MOS 1", 0x021A)]
    [TestCase("放电阻断 MOS 5", 0x0223)]
    [TestCase("769", 0x0301)]
    [TestCase("65535", 0xFFFF)]
    [TestCase("剩余容量", 0x0404)]
    public void SearchFindsTheExactParameterByNameKeyOrNumber(string text, int id)
    {
        var model = new BmsInjectionParameterPickerModel(false, null); model.Filter(text);
        Assert.That(model.VisibleParameters, Has.Count.EqualTo(1)); Assert.That(model.Candidate?.Id, Is.EqualTo(id));
    }

    [Test]
    public void PropertiesKeepDisplayUnitsAndCommandScopeAccurate()
    {
        BmsInjectionParameterChoice Get(ushort id) => BmsInjectionParameterChoice.All.Single(choice => choice.Id == id);
        Assert.That(Get(0x0101).Unit, Is.EqualTo("mV")); Assert.That(Get(0x0101).Resolution, Is.EqualTo("1 mV"));
        Assert.That(Get(0x0201).Resolution, Is.EqualTo("0.1 ℃")); Assert.That(Get(0x0201).Encoding, Does.Contain("int32"));
        Assert.That(Get(0x0301).Resolution, Is.EqualTo("仅 0 / 1")); Assert.That(Get(0x0301).Notes, Does.Contain("0 或 1"));
        Assert.That(Get(0x0501).Unit, Is.EqualTo("mA")); Assert.That(Get(0x0501).Resolution, Is.EqualTo("1 mA"));
        Assert.That(Get(0xFFFE).Operations, Is.EqualTo("仅设置")); Assert.That(Get(0xFFFE).Scope, Does.Contain("全部已配置"));
        Assert.That(Get(0xFFFF).Operations, Is.EqualTo("仅全部清除")); Assert.That(Get(0xFFFF).Notes, Does.Contain("未记录"));
        Assert.That(Get(0xFFFF).Label, Does.Not.Contain("固件"));
    }

    [Test]
    public void OrdinaryOnlyModeCannotFindOrSelectEitherSpecialCommand()
    {
        var model = new BmsInjectionParameterPickerModel(true, 0xFFFF);
        Assert.That(model.ParameterCount, Is.EqualTo(84)); Assert.That(model.CommandCount, Is.Zero);
        Assert.That(model.Categories, Has.Count.EqualTo(5));
        foreach (var search in new[] { "0xFFFF", "0xFFFE", "not_a_parameter" })
        {
            model.Filter(search); Assert.That(model.Candidate, Is.Null); Assert.That(model.VisibleParameters, Is.Empty);
            Assert.That(model.Categories.All(category => !category.IsAvailable), Is.True);
        }
        model.SelectParameter(BmsInjectionParameterChoice.All.Last()); Assert.That(model.Candidate, Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BrowsingAndCancelDoNotChangeStepsOrUnfinishedValues(bool preparation) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var step = Step(); var editor = new BmsInjectionStepListEditor([step], preparation, [], []);
        editor.ValueBox!.Text = "1e";
        var changes = 0; editor.Edited += (_, _) => changes++;
        var picker = editor.ParameterBox!.CreatePicker();
        picker.Loaded += (_, _) =>
        {
            ((TextBox)picker.FindName("SearchBox")).Text = "0x020A";
            Assert.That(editor.ParameterBox.SelectedValue, Is.EqualTo(step.ParameterId)); picker.Close();
        };
        Assert.That(picker.ShowDialog(), Is.False); editor.ParameterBox.ApplySelection(picker);
        Assert.That(editor.ParameterBox.SelectedValue, Is.EqualTo(step.ParameterId));
        Assert.That(editor.ValueBox.Text, Is.EqualTo("1e")); Assert.That(changes, Is.Zero);
        Assert.That(editor.SelectedId, Is.EqualTo(step.Id)); return Task.CompletedTask;
    });

    [Test]
    public void ConfirmingTheSameParameterPreservesTheUnfinishedInputAndDoesNotRaiseAnEdit() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionStepListEditor([Step()], false, [], []); editor.ValueBox!.Text = "1e";
        var changes = 0; editor.Edited += (_, _) => changes++;
        var picker = editor.ParameterBox!.CreatePicker(); picker.Loaded += (_, _) => picker.ConfirmSelection();
        Assert.That(picker.ShowDialog(), Is.True); editor.ParameterBox.ApplySelection(picker);
        Assert.That(editor.ValueBox.Text, Is.EqualTo("1e")); Assert.That(changes, Is.Zero); return Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void RealButtonOpensAnOwnedDialogAndCommitsTheChosenParameterOnce(bool preparation) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var step = Step(); var editor = new BmsInjectionStepListEditor([step], preparation, [], []);
        var owner = new Window { Width = 980, Height = 650, Content = editor };
        var changes = 0; editor.Edited += (_, _) => changes++;
        try
        {
            owner.Show();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var picker = Application.Current.Windows.OfType<BmsInjectionParameterPickerWindow>().Single();
                Assert.That(picker.Owner, Is.SameAs(owner));
                ((TextBox)picker.FindName("SearchBox")).Text = "单体电压 12";
                picker.ConfirmSelection();
            }));
            editor.ParameterBox!.OpenButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(editor.TryRead(out var saved), Is.True); Assert.That(saved.Single().ParameterId, Is.EqualTo(0x010C));
            Assert.That(saved.Single().Id, Is.EqualTo(step.Id)); Assert.That(editor.ValueUnit, Is.EqualTo("mV"));
            Assert.That(changes, Is.EqualTo(1)); Assert.That(owner.IsVisible, Is.True); Assert.That(owner.WindowState, Is.Not.EqualTo(WindowState.Minimized));
        }
        finally { owner.Close(); }
        return Task.CompletedTask;
    });

    [TestCase(false, 0xFFFE)]
    [TestCase(true, 0xFFFE)]
    [TestCase(false, 0xFFFF)]
    [TestCase(true, 0xFFFF)]
    public void ConfirmingSpecialCommandsKeepsTheExistingOperationAndVersionContracts(bool preparation, int id) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
            { ProtocolVersion = BmsInjectionParameters.LegacyProtocolVersion, Tests = [new() { Preparation = [Step()], Steps = [Step()] }] } };
        var suite = new BmsInjectionSuiteEditor(definition, []);
        var editor = preparation ? suite.PreparationEditor! : suite.StepsEditor!;
        var picker = editor.ParameterBox!.CreatePicker();
        picker.Loaded += (_, _) => { ((TextBox)picker.FindName("SearchBox")).Text = $"0x{id:X4}"; picker.ConfirmSelection(); };
        Assert.That(picker.ShowDialog(), Is.True); editor.ParameterBox.ApplySelection(picker);
        Assert.That(suite.TryRead(out var saved), Is.True);
        var step = (preparation ? saved!.Tests[0].Preparation : saved!.Tests[0].Steps).Single();
        Assert.That(step.ParameterId, Is.EqualTo(id)); Assert.That(editor.OperationBox!.IsEnabled, Is.False);
        Assert.That(step.Operation, Is.EqualTo(id == 0xFFFF ? TestInjectionOperation.Cancel : TestInjectionOperation.Set));
        Assert.That(saved.ProtocolVersion, Is.EqualTo(id == 0xFFFF ? BmsInjectionParameters.Version13 : BmsInjectionParameters.Version14));
        if (id == 0xFFFF) Assert.That(step.Value, Is.Null); else Assert.That(editor.ValueUnit, Is.EqualTo("mV"));
        return Task.CompletedTask;
    });

    [TestCase(false, 0x020B, "PMOS 温度 1")]
    [TestCase(true, 0x0223, "放电阻断 MOS 温度 5")]
    public void ConfirmingMosTemperatureUpdatesTheCaseVersionAndPreservesTheSignedValue(bool preparation, int id, string label) =>
        ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
            { ProtocolVersion = BmsInjectionParameters.Version14, Tests = [new() { Preparation = [Step()], Steps = [Step()] }] } };
        var suite = new BmsInjectionSuiteEditor(definition, []);
        Assert.That(suite.TryRead(out var unopened), Is.True);
        Assert.That(unopened!.ProtocolVersion, Is.EqualTo(BmsInjectionParameters.Version14));
        var editor = preparation ? suite.PreparationEditor! : suite.StepsEditor!;
        var picker = editor.ParameterBox!.CreatePicker();
        picker.Loaded += (_, _) => { ((TextBox)picker.FindName("SearchBox")).Text = $"0x{id:X4}"; picker.ConfirmSelection(); };
        Assert.That(picker.ShowDialog(), Is.True); editor.ParameterBox.ApplySelection(picker);
        Assert.That(editor.ParameterBox.Text, Is.EqualTo($"{label} (0x{id:X4})"));
        Assert.That(editor.OperationBox!.IsEnabled, Is.True);
        editor.ValueBox!.Text = "-12.3";
        Assert.That(suite.TryRead(out var saved), Is.True);
        Assert.That(saved!.ProtocolVersion, Is.EqualTo(BmsInjectionParameters.ProtocolVersion));
        var step = (preparation ? saved.Tests[0].Preparation : saved.Tests[0].Steps).Single();
        Assert.That(step.ParameterId, Is.EqualTo(id));
        Assert.That(step.Value!.PhysicalValue, Is.EqualTo(-12.3m));
        return Task.CompletedTask;
    });

    [Test]
    public void UnknownValueStaysVisibleUntilAnExplicitReplacementIsConfirmed() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var selector = new BmsInjectionParameterSelector { SelectedValue = 0x9999 };
        var picker = selector.CreatePicker();
        try
        {
            Assert.That(selector.Text, Does.Contain("9999"));
            ((TextBox)picker.FindName("SearchBox")).Text = "0x9999";
            Assert.That(((Button)picker.FindName("ConfirmButton")).IsEnabled, Is.False);
            selector.ApplySelection(picker); Assert.That(selector.SelectedValue, Is.EqualTo(0x9999));
        }
        finally { picker.Close(); }
        return Task.CompletedTask;
    });

    [TestCase(980, 650, 0x0101)]
    [TestCase(1180, 740, 0xFFFE)]
    [TestCase(980, 650, 0xFFFF)]
    public void SchemeARendersSeparatedRowsAndVisibleCommands(int width, int height, int id) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var picker = new BmsInjectionParameterPickerWindow(false, (ushort)id) { Width = width, Height = height };
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-injection-picker-wpf"); Directory.CreateDirectory(output);
        try
        {
            picker.Show();
            ProtocolTestWindowTests.Render(picker, width, height, Path.Combine(output, $"picker-{width}-{id:X4}.png"));
            var categories = (ListBox)picker.FindName("CategoryList"); var list = (ListBox)picker.FindName("ParameterList");
            var detail = (StackPanel)picker.FindName("DetailPanel"); var confirm = (Button)picker.FindName("ConfirmButton");
            Assert.That(categories.ActualWidth, Is.GreaterThanOrEqualTo(190)); Assert.That(list.ActualWidth, Is.GreaterThanOrEqualTo(300));
            Assert.That(detail.ActualWidth, Is.GreaterThanOrEqualTo(220)); Assert.That(list.ActualHeight, Is.GreaterThan(300));
            var bottom = confirm.TranslatePoint(new Point(confirm.ActualWidth, confirm.ActualHeight), (UIElement)picker.Content);
            Assert.That(bottom.X, Is.LessThanOrEqualTo(width)); Assert.That(bottom.Y, Is.LessThanOrEqualTo(height));
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var separator = Descendants(item).OfType<Border>().Single(border => border.Name == "ParameterDivider");
            Assert.That(separator.BorderThickness.Bottom, Is.EqualTo(1)); Assert.That(separator.ActualWidth, Is.GreaterThan(220));
            Assert.That(((TextBlock)picker.FindName("CandidateSummary")).Text, Does.Contain($"0x{id:X4}"));
        }
        finally { picker.Close(); }
        return Task.CompletedTask;
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static TestInjectionStep Step() => new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } };
}
