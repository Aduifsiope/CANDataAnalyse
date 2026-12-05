using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionFormLayoutTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void AlternatingPointerClicksSelectEntireStepRows(bool preparation) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionStepListEditor([
            new() { ParameterId = 0xFFFF, Operation = TestInjectionOperation.Cancel },
            new() { ParameterId = 0xFFFE, Value = new() { Parameter = "Voltage" } }],
            preparation, [new() { Name = "Voltage", DefaultValue = 3600, Unit = "mV" }], []);
        Render(editor, 760, 540, preparation ? "preparation-row-pointer" : "formal-row-pointer", () =>
        {
            for (var i = 0; i < 50; i++)
            {
                var index = (i + 1) % 2;
                editor.UpdateLayout();
                var row = (DataGridRow)editor.Table.ItemContainerGenerator.ContainerFromIndex(index);
                // Exercise both the beginning of the row and the empty part of the first cell.
                var point = row.TranslatePoint(new Point(i % 3 == 0 ? 16 : row.ActualWidth / 2, row.ActualHeight / 2), editor.Table);
                var hit = VisualTreeHelper.HitTest(editor.Table, point)?.VisualHit as UIElement;
                Assert.That(hit, Is.Not.Null, $"row hit {i} at {point}");
                var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, i * 12, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent };
                hit!.RaiseEvent(press);
                Assert.That(press.Handled, Is.True, $"click {i}");
                Assert.That(editor.Table.SelectedIndex, Is.EqualTo(index), $"click {i}");
                Assert.That(editor.ParameterBox!.SelectedValue, Is.EqualTo(index == 0 ? (ushort)0xFFFF : (ushort)0xFFFE), $"click {i}");
            }
            Assert.That(editor.TryRead(out var steps), Is.True);
            Assert.That(steps[1].Value!.Parameter, Is.EqualTo("Voltage"));
        });
        return Task.CompletedTask;
    });

    [Test]
    public void RapidStepSelectionKeepsTheEditorAndVisibleSelectionTogether() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var editor = new BmsInjectionStepListEditor([
            new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } },
            new() { ParameterId = 0x0102, Value = new() { PhysicalValue = 2.0m } }], true, [], []);
        var items = editor.Table.ItemsSource;
        for (var i = 0; i < 40; i++)
        {
            var index = i % 2;
            editor.Table.SelectedIndex = index;
            Assert.That(editor.ParameterBox!.SelectedValue, Is.EqualTo((ushort)(0x0101 + index)));
            editor.ValueBox!.Text = index == 0 ? "3500" : "2500";
            Assert.That(editor.Table.ItemsSource, Is.SameAs(items));
            Assert.That(editor.Table.SelectedIndex, Is.EqualTo(index));
        }
        return Task.CompletedTask;
    });

    [Test]
    public void PreparationConditionHighlightAndEditorStayOnTheSameRow() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var editor = new BmsInjectionConditionListEditor(
            [new() { Value = TestOperand.Numeric(256) }, new() { Value = TestOperand.Numeric(512) }], [], []);
        var panel = (StackPanel)editor.Content;
        var list = (ListBox)((Grid)panel.Children[1]).Children[0];

        list.SelectedIndex = 1;
        Assert.That(editor.Editor!.ValueEditor.NumberBox.Text, Is.EqualTo("512"));
        Assert.That(list.SelectedIndex, Is.EqualTo(1));
        editor.Editor.ValueEditor.NumberBox.Text = "513";
        list.SelectedIndex = 0;
        Assert.That(editor.Editor!.ValueEditor.NumberBox.Text, Is.EqualTo("256"));
        Assert.That(list.SelectedIndex, Is.Zero);

        editor.Editor.ValueEditor.NumberBox.Text = "invalid";
        list.SelectedIndex = 1;
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(editor.Editor.ValueEditor.NumberBox.Text, Is.EqualTo("invalid"));
        editor.Editor.ValueEditor.NumberBox.Text = "257";
        Assert.That(editor.TryRead(out var conditions), Is.True);
        Assert.That(conditions.Select(c => c.Value.Number), Is.EqualTo(new double?[] { 257, 513 }));
        return Task.CompletedTask;
    });

    [TestCase(880)]
    [TestCase(1360)]
    public void NativeAuthoringShowsNavigationAndOrderedStepTables(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionSuiteEditor(new()
        {
            FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
            {
                Tests = [new() { Name = "单体欠压保护", Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }] },
                    new() { Name = "单体欠压恢复" }]
            }
        }, []);
        Render(editor, width, 760, "native-authoring", () =>
        {
            Assert.That(Children(editor).OfType<TextBlock>().Any(t => t.Text == "用例列表" && t.ActualHeight > 0), Is.True);
            var table = editor.PreparationEditor!.Table;
            Assert.That(table.ActualWidth, Is.GreaterThan(300));
            Assert.That(table.RowHeight, Is.EqualTo(36));
            Assert.That(table.GridLinesVisibility, Is.EqualTo(DataGridGridLinesVisibility.None));
            Assert.That(table.CanUserSortColumns, Is.False);
            Assert.That(editor.TryRead(out var suite), Is.True);
            Assert.That(suite!.Tests.First().Preparation.Single().ParameterId, Is.EqualTo(0x0101));
        });
        return Task.CompletedTask;
    });

    [TestCase(620)]
    [TestCase(1800)]
    public void InjectionListsStayCompactAndLeftAligned(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var conditions = new BmsInjectionConditionListEditor([new()], [], []);
        Render(conditions, width, 650, "compact-conditions", () =>
        {
            var list = Children(conditions).OfType<ListBox>().First();
            Check(list, conditions);
        });
        foreach (var preparation in new[] { true, false })
        {
            var steps = new BmsInjectionStepListEditor([new() { ParameterId = 0x0101,
                Value = new() { PhysicalValue = 3.6m } }], preparation, [], []);
            Render(steps, width, 650, $"compact-steps-{preparation}", () =>
            {
                Check(steps.Table, steps);
                Assert.That(steps.Table.Columns.Sum(column => column.ActualWidth), Is.LessThanOrEqualTo(steps.Table.ActualWidth));
                Assert.That(steps.TryRead(out var saved), Is.True);
                Assert.That(saved.Single().ParameterId, Is.EqualTo(0x0101));
            });
        }
        return Task.CompletedTask;

        static void Check(FrameworkElement list, FrameworkElement editor)
        {
            Assert.That(list.ActualWidth, Is.EqualTo(Math.Min(950, editor.ActualWidth)).Within(1));
            Assert.That(list.TranslatePoint(new Point(), editor).X, Is.EqualTo(0).Within(1));
        }
    });

    [TestCase(980, 650)]
    [TestCase(1600, 900)]
    public void DocumentSummarySharesOneRowWithoutOverlappingThePropertiesButton(int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try
        {
            var name = (TextBlock)window.FindName("SuiteNameSummaryText"); var version = (TextBlock)window.FindName("VersionSummaryText");
            var button = (ToggleButton)window.FindName("SuitePropertiesButton"); var file = (TextBlock)window.FindName("DbcSummaryText");
            name.Text = "DM679 V1.6 软件保护"; version.Text = "V1.6";
            file.Text = "Greenway_Matrix_Protocol_very_long_battery_protection_signals.dbc";
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-header"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, $"dbc-inline-{width}.png"));
            var page = window.WorkspaceControl;
            Rect Bounds(FrameworkElement control) => control.TransformToAncestor(page).TransformBounds(new Rect(control.RenderSize));
            var nameBounds = Bounds(name); var versionBounds = Bounds(version); var buttonBounds = Bounds(button); var fileBounds = Bounds(file);
            Assert.That(buttonBounds.Top + buttonBounds.Height / 2, Is.EqualTo(nameBounds.Top + nameBounds.Height / 2).Within(1));
            Assert.That(fileBounds.Top + fileBounds.Height / 2, Is.EqualTo(versionBounds.Top + versionBounds.Height / 2).Within(1));
            Assert.That(fileBounds.Left, Is.GreaterThanOrEqualTo(versionBounds.Right + 8));
            Assert.That(buttonBounds.Left, Is.GreaterThanOrEqualTo(fileBounds.Right));
            Assert.That(buttonBounds.Right, Is.LessThanOrEqualTo(page.ActualWidth));
            Assert.That(name.ActualWidth, Is.InRange(60, 360));
            Assert.That(file.ActualWidth, Is.GreaterThanOrEqualTo(60));
            Assert.That(file.TextTrimming, Is.EqualTo(TextTrimming.CharacterEllipsis));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(980, 650)]
    [TestCase(1600, 900)]
    public void ActualInjectionWindowKeepsCompactFieldsInsideTheAvailableForm(int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new()
            {
                FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "电池保护功能测试", InjectionSuite = new()
                {
                    Parameters = [new() { Name = "标称电压", Unit = "mV", DefaultValue = 3600 }],
                    Tests = [new() { Name = "单体欠压保护", Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }] }]
                }
            });
            ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName("RulesTab");
            var directory = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-form-widths");
            Directory.CreateDirectory(directory);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(directory, $"window-design-{width}.png"));
            AssertWidth((TextBlock)window.FindName("SuiteNameSummaryText"), 360);
            AssertWidth(window.InjectionEditor!.PreparationEditor!.OperationBox!, 240);
            AssertWidth(window.InjectionEditor.PreparationEditor.ValueBox!, 220);
            ((TabControl)window.FindName("DesignTabs")).SelectedItem = window.FindName("InjectionParametersTab");
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(directory, $"window-parameters-{width}.png"));
            var editor = (FrameworkElement)((ContentControl)window.FindName("InjectionParametersEditorHost")).Content;
            var value = Children(editor).OfType<TextBox>().Single(box => box.Name == "InjectionParameterDefaultValueBox");
            AssertWidth(value, 220);
            var edge = value.TranslatePoint(new Point(value.ActualWidth, value.ActualHeight), editor);
            Assert.That(edge.X, Is.LessThanOrEqualTo(editor.ActualWidth));
            Assert.That(edge.Y, Is.LessThanOrEqualTo(editor.ActualHeight));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(980)]
    [TestCase(1600)]
    public void ParameterFieldsUseContentWidthsInsteadOfFillingTheWindow(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionParameterDeclarationsEditor(new()
        {
            FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Parameters = [new()
            {
                Name = "标称电压", Unit = "mV", DefaultValue = 3600, Minimum = 0, Maximum = 5000,
                Description = "测试准备阶段使用的单体电压。"
            }] }
        });
        Render(editor, width, 650, "parameters", () =>
        {
            foreach (var field in new[] { "DefaultValue", "Minimum", "Maximum" })
                AssertWidth(Box(field), 220);
            AssertWidth(Box("Name"), 420);
            AssertWidth(Box("Description"), 640);
            var unit = Children(editor).OfType<ComboBox>().Single();
            AssertWidth(unit, 160);
            Assert.That(Box("DefaultValue").Text, Is.EqualTo("3600"));
            foreach (var field in new[] { "Name", "DefaultValue", "Minimum", "Maximum", "Description" })
                Assert.That(Box(field).TextAlignment, Is.EqualTo(TextAlignment.Left));
            Assert.That(editor.TryRead(out var saved), Is.True);
            Assert.That(saved.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(3600));
            TextBox Box(string field) => Children(editor).OfType<TextBox>()
                .Single(box => box.Name == "InjectionParameter" + field + "Box");
        });
        return Task.CompletedTask;
    });

    [TestCase(620)]
    [TestCase(1400)]
    public void InjectionValueAndOperationStayCompactWithTheUnitBesideTheValue(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionStepListEditor([new()
            { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }], false, [], []);
        Render(editor, width, 420, "step", () =>
        {
            AssertWidth(editor.OperationBox!, 240);
            AssertWidth(editor.ValueBox!, 220);
            var unit = Children(editor).OfType<TextBlock>().Single(text => text.Text == "mV");
            var gap = unit.TranslatePoint(new Point(), editor).X -
                editor.ValueBox!.TranslatePoint(new Point(editor.ValueBox.ActualWidth, 0), editor).X;
            Assert.That(gap, Is.InRange(0, 12), "The unit belongs next to the value, not at the far edge of the form.");
        });
        return Task.CompletedTask;
    });

    [TestCase(620)]
    [TestCase(1400)]
    public void ConditionsKeepShortChoicesAndNumbersCompactButLeaveRoomForSignals(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new ProtocolConditionEditor(new()
        {
            Value = TestOperand.Numeric(60), DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 100 }
        }, [], []);
        Render(editor, width, 420, "condition", () =>
        {
            AssertWidth(editor.ComparisonBox, 240);
            AssertWidth(editor.ValidityBox, 240);
            AssertWidth(editor.ValidityValueBox, 220);
            AssertWidth(editor.ValueEditor.NumberBox, 220);
            AssertWidth(editor.SignalBox, 800);
            Assert.That(editor.SignalBox.ActualWidth, Is.GreaterThan(editor.ComparisonBox.ActualWidth));
            var expected = editor.ValueEditor.NumberBox.TranslatePoint(new Point(), editor);
            var mode = editor.ValueEditor.ModeBox.TranslatePoint(new Point(), editor);
            Assert.That(expected.X, Is.GreaterThanOrEqualTo(mode.X + editor.ValueEditor.ModeBox.ActualWidth));
        });
        return Task.CompletedTask;
    });

    private static IEnumerable<DependencyObject> Children(DependencyObject root) => BmsInjectionDesignWindowTests.Descendants(root);

    [TestCase(620)]
    [TestCase(1400)]
    public void BusinessParameterFieldsAndReferenceModeKeepTheirValuesWhenWidthsChange(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var parameter = new TestParameterDefinition
        {
            Name = "响应超时", Type = TestParameterType.Duration, Unit = "ms", Minimum = 0, Maximum = 10000,
            DefaultValue = TestOperand.Numeric(3000), Description = "业务响应的最长等待时间"
        };
        var editor = new ProtocolParameterEditor(parameter, []);
        Render(editor, width, 520, "business", () =>
        {
            AssertWidth(editor.TypeBox, 240); AssertWidth(editor.UnitBox, 160);
            AssertWidth(editor.MinimumBox, 220); AssertWidth(editor.MaximumBox, 220);
            AssertWidth(editor.ValueEditor.NumberBox, 220);
            Assert.That(editor.TryRead(out var saved), Is.True);
            Assert.That(saved, Is.EqualTo(parameter));
            foreach (var box in new[] { editor.NameBox, editor.UnitBox, editor.DescriptionBox,
                editor.MinimumBox, editor.MaximumBox, editor.ValueEditor.NumberBox })
                Assert.That(box.TextAlignment, Is.EqualTo(TextAlignment.Left));
            editor.TypeBox.SelectedValue = TestParameterType.Number;
            Assert.That(editor.ValueEditor.NumberBox.TextAlignment, Is.EqualTo(TextAlignment.Left));
        });
        var operand = new ProtocolOperandEditor(TestOperand.Reference(parameter.Name), TestParameterType.Duration, null, [parameter]);
        Render(operand, width, 120, "reference", () =>
        {
            AssertWidth(operand.ParameterBox, 330);
            Assert.That(operand.TryRead(out var reference), Is.True);
            Assert.That(reference.Parameter, Is.EqualTo(parameter.Name));
            operand.ModeBox.SelectedValue = "Fixed"; operand.NumberBox.Text = "250";
            operand.UpdateLayout();
            AssertWidth(operand.NumberBox, 220);
            Assert.That(operand.TryRead(out var fixedValue), Is.True);
            Assert.That(fixedValue.Number, Is.EqualTo(250));
        });
        return Task.CompletedTask;
    });

    private static void AssertWidth(FrameworkElement control, double maximum) =>
        Assert.That(control.ActualWidth, Is.InRange(60, maximum + 1), control.Name + " should shrink with the viewport and stop growing at its content width.");

    private static void Render(FrameworkElement editor, int width, int height, string name, Action check)
    {
        var directory = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-form-widths");
        Directory.CreateDirectory(directory);
        var window = new Window { Content = editor };
        try
        {
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(directory, $"{name}-{width}.png"));
            check();
        }
        finally { window.Close(); }
    }
}
