using System.Threading;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class NativeInjectionEditorTests
{
    [TestCase(true, 0x0101, "mV")]
    [TestCase(false, 0x0204, "degC")]
    public void InjectionValuePickerFiltersUnitsAndOnlyWritesBackOnConfirmation(bool preparation, int parameterId, string unit) =>
        ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var declarations = Enumerable.Range(1, 30)
            .Select(i => new TestInjectionParameter { Name = "阈值 " + i, Unit = unit, DefaultValue = i })
            .Append(new() { Name = "恢复阈值", Unit = unit, DefaultValue = 65, Description = "恢复条件使用" })
            .Append(new() { Name = "旧引用", Unit = "A", DefaultValue = 1, Description = "恢复条件使用" })
            .Append(new() { Name = "旧伏特参数", Unit = "V", DefaultValue = 3.6m }).ToArray();
        var editor = new BmsInjectionStepListEditor(
            [new() { ParameterId = (ushort)parameterId, Value = new() { Parameter = "旧引用" } }],
            preparation, declarations, []);
        var owner = new Window { Content = editor, Width = 680, Height = 570 };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            owner.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(editor.ReferenceButton!.Content.ToString(), Does.Contain("单位不匹配"));
            foreach (var confirm in new[] { false, true })
            {
                var opening = owner.Dispatcher.InvokeAsync(() =>
                    editor.ReferenceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                ProtocolParameterPicker? picker;
                while ((picker = owner.OwnedWindows.OfType<ProtocolParameterPicker>().FirstOrDefault(w => w.IsVisible)) is null)
                    await Task.Delay(20, timeout.Token);
                try
                {
                    Assert.That(picker.Table.Items.Count, Is.EqualTo(unit == "mV" ? 32 : 31));
                    Assert.That(picker.Table.SelectedIndex, Is.EqualTo(-1));
                    picker.Search.Text = "恢复条件使用";
                    Assert.That(picker.Table.Items.Count, Is.EqualTo(1));
                    picker.Table.SelectedIndex = 0;
                    if (confirm) Click(picker, "使用此参数"); else picker.Close();
                    await opening.Task.WaitAsync(timeout.Token);
                    Assert.That(editor.TryRead(out var steps), Is.True);
                    Assert.That(steps.Single().Value!.Parameter, Is.EqualTo(confirm ? "恢复阈值" : "旧引用"));
                    Assert.That(editor.ValueUnit, Is.EqualTo(confirm ? unit : "A"));
                }
                finally { if (picker.IsVisible) picker.Close(); }
            }
        }
        finally { owner.Close(); }
    });

    [Test]
    public void UnitErrorTextUsesTheFieldRequirementInsteadOfAssumingDuration() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var issue = new TestCaseIssue("PARAMETER_UNIT_MISMATCH", Guid.NewGuid(), "InjectionSuite.Tests[8].Steps[0].Value.Parameter")
        {
            UnitMismatch = new("过温保护一级温度", "V", "degC")
        };
        Assert.That(ProtocolIssueText.Format(issue), Does.Contain("参数「过温保护一级温度」的单位不匹配：当前为 V，此处要求 degC。"));
        Assert.That(ProtocolIssueText.Format(issue), Does.Not.Contain("ms"));
        Assert.That(ProtocolIssueText.Format(issue with { UnitMismatch = new("电压", "", "mV", "V") }),
            Does.Contain("当前为 无单位，此处要求 mV 或 V。"));
        Assert.That(ProtocolIssueText.Format(issue with { UnitMismatch = new("响应期限", "s", "ms") }),
            Does.Contain("当前为 s，此处要求 ms。"));
        Assert.That(ProtocolIssueText.Format(issue with { UnitMismatch = null }), Does.Not.Contain("ms"));
        return Task.CompletedTask;
    });

    [Test]
    public void TimePickerFiltersCompatibleChoicesAndCommitsOnlyOnConfirmation() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new ProtocolOperandEditor(TestOperand.Reference("DelayA"), TestParameterType.Duration, null,
        [
            new() { Name = "DelayA", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(3000) },
            new() { Name = "DelayB", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(5000), Description = "恢复" },
            new() { Name = "Seconds", Type = TestParameterType.Duration, Unit = "s", DefaultValue = TestOperand.Numeric(1) }
        ]);
        var owner = new Window { Content = editor, Width = 500, Height = 240 };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            owner.Show();
            foreach (var confirm in new[] { false, true })
            {
                var result = owner.Dispatcher.InvokeAsync(editor.ShowParameterPicker);
                ProtocolParameterPicker? picker;
                while ((picker = owner.OwnedWindows.OfType<ProtocolParameterPicker>().FirstOrDefault(w => w.IsVisible)) is null)
                    await Task.Delay(20, timeout.Token);
                try
                {
                    Assert.That(picker.Search.Text, Is.Empty);
                    Assert.That(picker.Table.Items.Count, Is.EqualTo(2));
                    picker.Search.Text = "恢复";
                    Assert.That(picker.Table.Items.Count, Is.EqualTo(1));
                    picker.Table.SelectedIndex = 0;
                    if (confirm) Click(picker, "使用此参数"); else picker.Close();
                    Assert.That(await result.Task.WaitAsync(timeout.Token), Is.EqualTo(confirm));
                    Assert.That(editor.ParameterBox.SelectedValue, Is.EqualTo(confirm ? "DelayB" : "DelayA"));
                }
                finally { if (picker.IsVisible) picker.Close(); }
            }
        }
        finally { owner.Close(); }
    });

    [Test]
    public void AuthoringRailShowsEachCaseStatusAndRefreshesAfterEditing() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var active = new NativeInjectionAuthoringView.Case("单体过压一级", true, 2, 1);
        var inactive = new NativeInjectionAuthoringView.Case("单体过压恢复一级", false, 0, 1);
        var model = new NativeInjectionAuthoringView.Snapshot(0, [active, inactive], active.name, true, "", []);
        var editor = new NativeInjectionAuthoringView(() => model, (_, _, _) => true);
        editor.Refresh();
        var window = new Window { Content = editor, Width = 980, Height = 520 };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            string[] RowText(int index) => Visuals((ListBoxItem)editor.Cases.ItemContainerGenerator.ContainerFromIndex(index))
                .OfType<TextBlock>().Select(block => block.Text).ToArray();
            Assert.That(RowText(0), Does.Contain("已启用"));
            Assert.That(RowText(1), Does.Contain("已停用"), "The unselected row must show its own status.");
            Assert.That(editor.Cases.ActualWidth, Is.GreaterThanOrEqualTo(280));
            model = model with { cases = [active with { enabled = false }, inactive], enabled = false };
            editor.Refresh();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(RowText(0), Does.Contain("已停用"));
            Assert.That(editor.Cases.SelectedIndex, Is.Zero);
        }
        finally { window.Close(); }
    });

    [Test]
    public void SavedDraftAppearsInEachNativeStageWithoutCreatingExecutionSteps() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var draft = new TestInjectionDraft("隔离仿真初态", "目标位清零", "输入参数快照", "持续观察 60 秒");
        var item = new TestInjectionDefinition { Name = "边界草稿", Enabled = false, Draft = draft };
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Tests = [item] } };
        var reopened = CanDataAnalyse.Core.ProtocolTesting.Storage.TestCaseSerializer
            .Deserialize(CanDataAnalyse.Core.ProtocolTesting.Storage.TestCaseSerializer.Serialize(definition))
            .InjectionSuite!.Tests.Single();
        Assert.That(reopened.Draft, Is.EqualTo(draft));
        Assert.That(reopened.Steps, Is.Empty);
        Assert.That(reopened.Responses, Is.Empty);
        var model = new NativeInjectionAuthoringView.Snapshot(0, [new(reopened.Name, false, 0, 0, true)],
            reopened.Name, false, "", [], reopened.Draft);
        var editor = new NativeInjectionAuthoringView(() => model, (_, _, _) => true);
        editor.Refresh();
        var texts = editor.Stages.Items.OfType<TabItem>()
            .Select(tab => ((DockPanel)tab.Content).Children.OfType<Grid>().Single()
                .Children.OfType<TextBlock>().Single().Text);
        Assert.That(texts, Is.EqualTo(new[] { draft.Preparation, draft.InitialState, draft.Input, draft.Verification }
            .Select(text => "配置草稿（无发送步骤）\n\n" + text)));
        return Task.CompletedTask;
    });

    [Test]
    public void LongAuthoringStageOnlyCreatesRowsNearTheViewport() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        const int stepCount = 800;
        var steps = Enumerable.Range(1, stepCount).Select(i => new[] { i.ToString(), "单体电压", "3600 mV" }).ToArray();
        var editor = new NativeInjectionAuthoringView(
            () => new(0, [new("长用例", true, stepCount, 0)], "长用例", true, "3000 ms", [steps, [], [], []]),
            (_, _, _) => true);
        editor.Refresh();
        var window = new Window { Content = editor, Width = 940, Height = 520 };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var table = Visuals(editor.Stages).OfType<DataGrid>().Single();
            Assert.That(table.Items.Count, Is.EqualTo(stepCount));
            var realized = Visuals(table).OfType<DataGridRow>().Count();
            TestContext.WriteLine($"Realized {realized} of {stepCount} rows before scrolling.");
            Assert.That(realized, Is.InRange(1, 60), "Only a viewport and a small cache should be realized.");
            var scroll = Visuals(table).OfType<ScrollViewer>().First();
            Assert.That(VirtualizingPanel.GetScrollUnit(table), Is.EqualTo(ScrollUnit.Pixel));
            scroll.ScrollToEnd();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(table.ItemContainerGenerator.ContainerFromIndex(stepCount - 1), Is.TypeOf<DataGridRow>());
            Assert.That(Visuals(table).OfType<DataGridRow>().Count(), Is.InRange(1, 60));
        }
        finally { window.Close(); }
    });

    [Test]
    public void ScrollingParameterRowsCreatesEditorsOnlyOnDemand() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var names = Enumerable.Range(0, 300).Select(i => $"行 {i}").ToArray();
        var edits = new List<int>();
        var view = new NativeParameterTable("参数", [new("Name", "参数名称", 1)],
            () => names.Select(name => new[] { new NativeParameterTable.Cell(name) }).ToArray(),
            (action, row, _, value) =>
            {
                if (action != "edit") return false;
                edits.Add(row);
                names[row] = value;
                return true;
            }, () => null);
        view.Refresh();
        var window = new Window { Content = view, Width = 600, Height = 420 };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var table = view.Table;
            Assert.That(Visuals(table).OfType<TextBox>(), Is.Empty);
            Assert.That(VirtualizingPanel.GetVirtualizationMode(table), Is.EqualTo(VirtualizationMode.Recycling));
            foreach (var index in new[] { 100, 150, 220, 299, 0 })
            {
                var row = table.Items[index];
                table.ScrollIntoView(row);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.That(Visuals(table).OfType<TextBox>().Count(), Is.LessThanOrEqualTo(1));
                var box = Cell(table, "参数名称", index);
                Assert.That(box.Text, Is.EqualTo(names[index]));
                Edit(box, "改为 " + index);
                Assert.That(edits[^1], Is.EqualTo(index));
            }
            Assert.That(Visuals(table).OfType<DataGridRow>().Count(), Is.InRange(1, 40));
        }
        finally { window.Close(); }
    });

    [Test]
    public void NativeWorkbenchKeepsLongCaseListSeparateAndDeletesOnlyTheSelectedCase() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 980, Height = 650 };
        try
        {
            var tests = Enumerable.Range(1, 30).Select(i => new TestInjectionDefinition { Name = "用例 " + i }).ToArray();
            control.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Tests = tests } });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var authoring = control.NativeAuthoring!;
            var cases = authoring.Cases;
            var stagesTop = authoring.Stages.TranslatePoint(new(0, 0), authoring).Y;
            var scrollbar = Visuals(cases).OfType<ScrollViewer>().Single();
            scrollbar.ScrollToBottom();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(scrollbar.VerticalOffset, Is.GreaterThan(0));
            Assert.That(authoring.Stages.TranslatePoint(new(0, 0), authoring).Y, Is.EqualTo(stagesTop));
            for (var i = 0; i < 20; i++) cases.SelectedIndex = i % 2;
            cases.SelectedIndex = 29;
            Click(authoring, "删除");
            var saved = control.Workspace.Document.Definition.InjectionSuite!.Tests;
            Assert.That(saved.Select(test => test.Id), Is.EqualTo(tests.Take(29).Select(test => test.Id)));
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    [Test]
    public void NativeBusinessCellsKeepInvalidDraftVisibleAndThenCommitWholeRow() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 1180, Height = 740 };
        try
        {
            control.SetDefinition(new()
            {
                FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new(),
                Parameters = [new() { Name = "Deadline", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(200), Description = "Original" }]
            });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            ((TabControl)control.FindName("DesignTabs")).SelectedItem = control.FindName("ParametersTab");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var table = control.NativeBusinessParameters!.Table;
            var number = Cell(table, "默认值");
            Edit(number, "bad-number");
            var description = Cell(table, "说明");
            Edit(description, "FromDraft");
            Assert.That(description.Text, Is.EqualTo("FromDraft"));
            Assert.That(control.Workspace.Document.Definition.Parameters[0].Description, Is.EqualTo("Original"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            number = Cell(table, "默认值");
            Assert.That(number.Text, Is.EqualTo("bad-number"));
            Edit(number, "250");
            Assert.That(control.Workspace.Document.Definition.Parameters[0].DefaultValue.Number, Is.EqualTo(250));
            Assert.That(control.Workspace.Document.Definition.Parameters[0].Description, Is.EqualTo("FromDraft"));
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    [Test]
    public void SavingAStagePreservesTheEntireUncommittedBusinessParameterRow() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 1180, Height = 740 };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            control.SetDefinition(new()
            {
                FormatVersion = TestCaseDefinition.InjectionFormatVersion,
                Parameters = [new() { Name = "Deadline", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(200), Description = "Original" }],
                InjectionSuite = new() { Tests = [new() { Name = "过压测试", Steps = [new() { ParameterId = 0x0101, Operation = TestInjectionOperation.Cancel }] }] }
            });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            ((TabControl)control.FindName("DesignTabs")).SelectedItem = control.FindName("ParametersTab");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var table = control.NativeBusinessParameters!.Table;
            Edit(Cell(table, "默认值"), "bad-number");
            Edit(Cell(table, "说明"), "FromDraft");

            control.NativeAuthoring!.ShowStage(3);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var opened = window.Dispatcher.InvokeAsync(() => Click(control.NativeAuthoring!, "编辑"));
            Window? dialog;
            while ((dialog = window.OwnedWindows.OfType<Window>().FirstOrDefault(item => item.IsVisible)) is null)
                await Task.Delay(25, timeout.Token);
            Click(dialog, "保存用例");
            await opened.Task.WaitAsync(timeout.Token);

            var row = control.BusinessParameterRows().Single();
            Assert.Multiple(() =>
            {
                Assert.That(row[3].value, Is.EqualTo("bad-number"));
                Assert.That(row[3].invalid, Is.True);
                Assert.That(row[7].value, Is.EqualTo("FromDraft"));
            });
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    [Test]
    public void BusinessParameterDraftRecoveryPreservesUncommittedType() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var original = new TestParameterDefinition
        {
            Name = "Deadline", Type = TestParameterType.Number, Unit = "mV",
            DefaultValue = TestOperand.Numeric(200), Description = "Original"
        };
        var editor = new ProtocolParameterEditor(original, []);
        editor.TypeBox.SelectedValue = TestParameterType.Duration;
        editor.ValueEditor.NumberBox.Text = "250";
        editor.DescriptionBox.Text = "FromDraft";
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        editor.CaptureDraftText(fields, "Parameters[0]");

        var restored = new ProtocolParameterEditor(original, []);
        restored.RestoreRecovery(fields, "Parameters[0]");

        Assert.Multiple(() =>
        {
            Assert.That(restored.TypeBox.SelectedValue, Is.EqualTo(TestParameterType.Duration));
            Assert.That(restored.ValueEditor.NumberBox.Text, Is.EqualTo("250"));
            Assert.That(restored.DescriptionBox.Text, Is.EqualTo("FromDraft"));
        });
        return Task.CompletedTask;
    });

    [Test]
    public void BusinessParameterDraftRecoveryPreservesEnumSignalAndDefault() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var signal = new CanSignalDefinition("State", 0, 8, SignalByteOrder.Intel, false,
            1, 0, 0, 1, "", [], [new(0, "off"), new(1, "on")]);
        var message = new CanMessageDefinition(0x301, CanFrameFormat.Standard, "Status", 8, "BMS", [signal]);
        var reference = new TestSignalReference(0x301, CanFrameFormat.Standard, null, "Status", "State", "");
        var choice = new ProtocolSignalChoice(reference, message, signal);
        var original = new TestParameterDefinition
        {
            Name = "StateParameter", Type = TestParameterType.Number,
            DefaultValue = TestOperand.Numeric(0)
        };
        var editor = new ProtocolParameterEditor(original, [choice]);
        editor.TypeBox.SelectedValue = TestParameterType.DbcEnum;
        editor.EnumSignalBox.SelectedItem = choice;
        editor.SetEnumDefault(1, "on");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        editor.CaptureDraftText(fields, "Parameters[0]");

        var restored = new ProtocolParameterEditor(original, [choice]);
        restored.RestoreRecovery(fields, "Parameters[0]");
        Assert.That(restored.TryRead(out var parameter), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(parameter.Type, Is.EqualTo(TestParameterType.DbcEnum));
            Assert.That(parameter.EnumSignal, Is.EqualTo(reference));
            Assert.That(parameter.DefaultValue.Enumeration, Is.EqualTo(new TestEnumValue(1, "on")));
        });
        return Task.CompletedTask;
    });

    [Test]
    public void BusinessParameterDraftRecoveryPreservesSameEnumDefaultAfterSignalRebind() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var state = new CanSignalDefinition("State", 0, 8, SignalByteOrder.Intel, false,
            1, 0, 0, 1, "", [], [new(0, "off"), new(1, "on")]);
        var stateB = new CanSignalDefinition("StateB", 8, 8, SignalByteOrder.Intel, false,
            1, 0, 0, 1, "", [], [new(0, "off"), new(1, "on")]);
        var message = new CanMessageDefinition(0x301, CanFrameFormat.Standard, "Status", 8, "BMS", [state, stateB]);
        var stateReference = new TestSignalReference(0x301, CanFrameFormat.Standard, null, "Status", "State", "");
        var stateBReference = stateReference with { SignalName = "StateB" };
        var stateChoice = new ProtocolSignalChoice(stateReference, message, state);
        var stateBChoice = new ProtocolSignalChoice(stateBReference, message, stateB);
        var original = new TestParameterDefinition
        {
            Name = "StateParameter", Type = TestParameterType.DbcEnum,
            EnumSignal = stateReference, DefaultValue = TestOperand.Enum(1, "on")
        };
        var editor = new ProtocolParameterEditor(original, [stateChoice, stateBChoice]);
        editor.EnumSignalBox.SelectedItem = stateBChoice;
        editor.SetEnumDefault(1, "on");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        editor.CaptureDraftText(fields, "Parameters[0]");

        var restored = new ProtocolParameterEditor(original, [stateChoice, stateBChoice]);
        restored.RestoreRecovery(fields, "Parameters[0]");
        Assert.That(restored.TryRead(out var parameter), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(parameter.EnumSignal, Is.EqualTo(stateBReference));
            Assert.That(parameter.DefaultValue.Enumeration, Is.EqualTo(new TestEnumValue(1, "on")));
        });
        return Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void AddingParameterRevealsAndFocusesItsName(bool injectionValue) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 1180, Height = 720 };
        try
        {
            var names = Enumerable.Range(1, 40).Select(index => $"阈值 {index}").ToArray();
            control.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion,
                InjectionSuite = new() { Parameters = names.Select(name => new TestInjectionParameter { Name = name, Unit = "mV" }).ToArray() },
                Parameters = names.Select(name => new TestParameterDefinition
                    { Name = name + " 时间", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(200) }).ToArray() });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            ((TabControl)control.FindName("DesignTabs")).SelectedItem =
                control.FindName(injectionValue ? "InjectionParametersTab" : "ParametersTab");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            var view = injectionValue ? control.NativeInjectionParameters! : control.NativeBusinessParameters!;
            Click(view, "搜索");
            var search = Visuals(view).OfType<TextBox>()
                .Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "搜索参数");
            search.Text = "阈值 40";
            Assert.That(view.Table.Items.Count, Is.EqualTo(1));
            Click(view, "新增参数");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(view.Table.Items.Count, Is.EqualTo(names.Length + 1));
            Assert.That(view.Table.SelectedIndex, Is.EqualTo(names.Length));
            var newRow = view.Table.SelectedItem;
            var nameColumn = view.Table.Columns.Single(column => Equals(column.Header, "参数名称"));
            var nameCell = (ContentControl)nameColumn.GetCellContent(newRow);
            Assert.That(nameCell.Content, Is.TypeOf<TextBox>());
            Assert.That(Keyboard.FocusedElement, Is.SameAs(nameCell.Content));
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void SelectedInjectionParameterCanBeDeletedOrShowsItsReference(bool referenced) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 1180, Height = 720 };
        try
        {
            control.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
            {
                Parameters = [new() { Name = "Nominal", Unit = "mV", DefaultValue = 3600 },
                    new() { Name = "Threshold", Unit = "mV", DefaultValue = 4200 }],
                Tests = referenced ? [new() { Name = "过压一级", Enabled = false, Steps =
                    [new() { ParameterId = 0x0101, Value = new() { Parameter = "Threshold" } }] }] : []
            } });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            ((TabControl)control.FindName("DesignTabs")).SelectedItem = control.FindName("InjectionParametersTab");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var view = control.NativeInjectionParameters!;
            view.Table.SelectedIndex = 1;
            var delete = Visuals(view).OfType<Button>().SingleOrDefault(button => Equals(button.Content, "删除当前参数"));
            Assert.That(delete, Is.Not.Null, "Row selection should expose a delete command without a batch checkbox.");
            Assert.That(delete!.IsVisible && delete.IsEnabled, Is.True);
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var suite = control.Workspace.Document.Definition.InjectionSuite!;
            Assert.That(suite.Parameters.Select(parameter => parameter.Name),
                Is.EqualTo(referenced ? new[] { "Nominal", "Threshold" } : new[] { "Nominal" }));
            Assert.That(view.Table.Items.Count, Is.EqualTo(referenced ? 2 : 1));
            if (referenced)
                Assert.That(Visuals(view).OfType<TextBlock>().Any(block =>
                    block.Text.Contains("过压一级") && block.Text.Contains("正式注入第 1 步")), Is.True);
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    [Test]
    public void NativeBatchDeleteOnlyActsOnTheVisibleMarkedRows() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var names = new List<string> { "匹配 A", "匹配 B", "其他" };
        var removed = new List<string>();
        var view = new NativeParameterTable("参数", [new("Name", "参数名称", 1)],
            () => names.Select(name => new[] { new NativeParameterTable.Cell(name) }).ToArray(),
            (action, row, _, value) =>
            {
                if (action == "edit") { names[row] = value; return true; }
                if (action != "delete") return false;
                removed.Add(names[row]); names.RemoveAt(row);
                return true;
            }, () => null);
        view.Refresh();
        var window = new Window { Content = view, Width = 620, Height = 400 };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Click(view, "搜索");
            var search = BmsInjectionDesignWindowTests.Descendants(view).OfType<TextBox>()
                .Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "搜索参数");
            search.Text = "匹配";
            Assert.That(view.Table.Items.Count, Is.EqualTo(2));
            ((CheckBox)view.Table.Columns[0].Header).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Edit(Cell(view.Table, "参数名称", 1), "改为不可见");
            Assert.That(view.Table.Items.Count, Is.EqualTo(1));
            Click(view, "删除");
            Assert.That(removed, Is.EqualTo(new[] { "匹配 A" }));
            Assert.That(names, Is.EqualTo(new[] { "改为不可见", "其他" }));
        }
        finally { window.Close(); }
    });

    [Test]
    public void ToolbarSwitchUpdatesOnlyTheSelectedCase() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 980, Height = 650 };
        try
        {
            control.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
                { Tests = [new() { Name = "过压一级" }, new() { Name = "过压二级", Enabled = false }] } });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var view = control.NativeAuthoring!;
            var toggle = Visuals(view).OfType<System.Windows.Controls.Primitives.ToggleButton>()
                .Single(button => button.Name == "InjectionTestEnabledSwitch");
            Assert.That(toggle, Is.Not.InstanceOf<CheckBox>());
            bool[] States() => control.Workspace.Document.Definition.InjectionSuite!.Tests.Select(test => test.Enabled).ToArray();
            view.Cases.SelectedIndex = 1;
            Assert.That(toggle.IsChecked, Is.False);
            toggle.IsChecked = true;
            Assert.That(States(), Is.EqualTo(new[] { true, true }));
            view.Cases.SelectedIndex = 0;
            toggle.IsChecked = false;
            Assert.That(States(), Is.EqualTo(new[] { false, true }));
            Assert.That(view.Cases.SelectedIndex, Is.Zero);
            Assert.That(control.Workspace.Document.IsDirty, Is.True);
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    [Test]
    public void NativeStageButtonsKeepCancelAndSaveTransactional() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = 980, Height = 650 };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            control.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Tests = [new() { Name = "原用例" }] } });
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("RulesTab");
            window.Show();
            foreach (var save in new[] { false, true })
            {
                var opened = window.Dispatcher.InvokeAsync(() => Click(control.NativeAuthoring!, "基本信息"));
                Window? dialog;
                while ((dialog = window.OwnedWindows.OfType<Window>().FirstOrDefault(item => item.IsVisible)) is null)
                    await Task.Delay(25, timeout.Token);
                try
                {
                    Assert.That(dialog.ResizeMode, Is.EqualTo(ResizeMode.NoResize));
                    Assert.That(Visuals(dialog).OfType<CheckBox>(), Is.Empty);
                    var name = BmsInjectionDesignWindowTests.Descendants(dialog).OfType<TextBox>()
                        .Single(box => box.Name == "InjectionTestNameBox");
                    name.Text = "修改后";
                    if (save) Click(dialog, "保存用例"); else dialog.Close();
                    await opened.Task.WaitAsync(timeout.Token);
                    Assert.That(control.Workspace.Document.Definition.InjectionSuite!.Tests.Single().Name,
                        Is.EqualTo(save ? "修改后" : "原用例"));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    private static void Edit(TextBox box, string text)
    {
        box.Text = text;
        box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static TextBox Cell(DataGrid table, string header, int index = 0)
    {
        var column = table.Columns.Single(column => Equals(column.Header, header));
        var row = table.Items[index];
        table.ScrollIntoView(row, column); table.UpdateLayout();
        var host = (ContentControl)column.GetCellContent(row);
        if (host.Content is not TextBox)
            host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        return (TextBox)host.Content;
    }

    private static void Click(DependencyObject root, string text) =>
        BmsInjectionDesignWindowTests.Descendants(root).OfType<Button>().First(button => Equals(button.Content, text))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Visuals(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    [Test]
    public void BusinessParameterInvalidDraftRemainsInSnapshotAndReferencedNameIsProtected() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        try
        {
            control.SetDefinition(new()
            {
                FormatVersion = TestCaseDefinition.InjectionFormatVersion,
                Parameters = [new() { Name = "Deadline", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(200) }],
                InjectionSuite = new() { Tests = [new() { Name = "欠压测试", Response = new() { ResponseMilliseconds = TestOperand.Reference("Deadline") } }] }
            });
            Assert.That(control.ApplyBusinessParameterChange("edit", 0, "DefaultValue", "bad-number"), Is.False);
            var draft = control.BusinessParameterRows()[0][3];
            Assert.That(draft.value, Is.EqualTo("bad-number"));
            Assert.That(draft.invalid, Is.True);
            Assert.That(control.Workspace.Document.Definition.Parameters[0].DefaultValue.Number, Is.EqualTo(200));
            ((TabControl)control.FindName("WorkspaceTabs")).SelectedItem = control.FindName("InjectionExecutionTab");
            ((Button)control.FindName("ValidateCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(((TabControl)control.FindName("WorkspaceTabs")).SelectedItem, Is.SameAs(control.FindName("RulesTab")));
            Assert.That(((TabControl)control.FindName("DesignTabs")).SelectedItem, Is.SameAs(control.FindName("ParametersTab")));
            var issue = (ProtocolIssueRow)((ListBox)control.FindName("IssueList")).SelectedItem;
            Assert.That(issue.Issue.FieldPath, Is.EqualTo("Parameters[0].DefaultValue"));
            Assert.That(control.ApplyBusinessParameterChange("edit", 0, "DefaultValue", "250"), Is.True);
            Assert.That(control.ApplyBusinessParameterChange("edit", 0, "Name", "Renamed"), Is.False);
            Assert.That(control.ApplyBusinessParameterChange("delete", 0, "", ""), Is.False);
            Assert.That(control.Workspace.Document.Definition.Parameters.Single().Name, Is.EqualTo("Deadline"));
            Assert.That(control.Workspace.Document.Definition.InjectionSuite!.Tests[0].Response!.ResponseMilliseconds.Parameter,
                Is.EqualTo("Deadline"));
        }
        finally { await control.DisposeAsync(); }
    });

    [Test]
    public void AuthoringSummaryShowsBothBoundsAndTimingDetails() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        try
        {
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { Parameter = "Voltage" } };
            var condition = new TestSignalCondition
                { Comparison = TestComparison.Inside, Value = TestOperand.Numeric(10), UpperValue = TestOperand.Numeric(20) };
            control.SetDefinition(new()
            {
                FormatVersion = TestCaseDefinition.InjectionFormatVersion,
                Parameters = [new() { Name = "Deadline", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(3000) }],
                InjectionSuite = new() { Parameters = [new() { Name = "Voltage", Unit = "mV", DefaultValue = 3400 }], Tests = [new()
                {
                    Name = "Test", Steps = [step], PreparationTimeoutMilliseconds = TestOperand.Numeric(5200),
                    PreparationConditions = [condition, condition with { UpperValue = TestOperand.Numeric(80) }],
                    Response = new() { TriggerStepId = step.Id, Target = condition, UseTimingTolerance = true,
                        TimingToleranceMilliseconds = 200, ResponseMilliseconds = new() { Parameter = "Deadline" } }
                }] }
            });
            var model = JsonSerializer.SerializeToElement(control.BuildAuthoringSnapshot());
            Assert.That(model.GetProperty("preparationTimeout").GetString(), Is.EqualTo("5200 ms"));
            var stages = model.GetProperty("sections");
            Assert.That(stages[1][0][2].GetString(), Does.EndWith("[10, 20]"));
            Assert.That(stages[1][1][2].GetString(), Does.EndWith("[10, 80]"));
            Assert.That(stages[2][0][2].GetString(), Is.EqualTo("$Voltage（默认：3400 mV）"));
            Assert.That(stages[3][0][3].GetString(), Is.EqualTo("$Deadline（默认：3000 ms）"));
            Assert.That(stages[3][0][0].GetString(), Is.EqualTo("1"));
            Assert.That(stages[3][0][4].GetString(), Does.StartWith("1."));
            Assert.That(stages[3][0][5].GetString(), Is.EqualTo("200 ms"));
        }
        finally { await control.DisposeAsync(); }
    });

    [TestCase("InjectionSuite.Tests[1].Preparation[0].Value", 1)]
    [TestCase("InjectionSuite.Tests[1].PreparationConditions[0].Value", 2)]
    [TestCase("InjectionSuite.Tests[1].PreparationTimeoutMilliseconds", 2)]
    [TestCase("InjectionSuite.Tests[1].Steps[2].DelayAfterPreviousMilliseconds", 3)]
    [TestCase("InjectionSuite.Tests[1].Response.TriggerStepId", 4)]
    public void IssuePathMapsToActualAuthoringSection(string path, int section) =>
        Assert.That(InjectionTestWorkspaceControl.AuthoringSectionForIssue(path), Is.EqualTo(section));

    [Test]
    public void StageEditorsCanBeMovedToFocusedDialogsWithoutChangingTheCase() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var original = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
        {
            Tests = [new() { Name = "Under voltage", Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }] }]
        } };
        for (var section = 0; section < 5; section++)
        {
            var staged = new BmsInjectionSuiteEditor(original, [], original.InjectionSuite.Tests[0].Id);
            Assert.That(staged.TakeSection(section), Is.InstanceOf<StackPanel>());
            Assert.That(staged.TryRead(out var suite), Is.True);
            Assert.That(suite!.Tests[0].Preparation.Single().Value!.PhysicalValue, Is.EqualTo(3.6m));
        }
        return Task.CompletedTask;
    });

    [Test]
    public void BusinessParameterEditsUpdateTheCaseWithoutASideForm() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        try
        {
            Assert.That(control.ApplyBusinessParameterChange("add", -1, "", ""), Is.True);
            Assert.That(control.ApplyBusinessParameterChange("edit", 0, "Name", "Deadline"), Is.True);
            Assert.That(control.ApplyBusinessParameterChange("edit", 0, "Type", "Duration"), Is.True);
            Assert.That(control.ApplyBusinessParameterChange("edit", 0, "DefaultValue", "3000"), Is.True);
            var result = control.Workspace.Document.Definition.Parameters.Single();
            Assert.That(result.Name, Is.EqualTo("Deadline"));
            Assert.That(result.Type, Is.EqualTo(TestParameterType.Duration));
            Assert.That(result.Unit, Is.EqualTo("ms"));
            Assert.That(result.DefaultValue.Number, Is.EqualTo(3000));
        }
        finally { await control.DisposeAsync(); }
    });

    [Test]
    public void InlineInjectionEditsUseExistingRangeValidation() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var editor = new BmsInjectionParameterDeclarationsEditor(new()
        {
            FormatVersion = TestCaseDefinition.InjectionFormatVersion,
            InjectionSuite = new() { Parameters = [new() { Name = "Voltage", DefaultValue = 3600, Unit = "mV", Maximum = 5000 }] }
        });
        Assert.That(editor.ApplyTableEdit("edit", 0, "DefaultValue", "5001"), Is.False);
        Assert.That(editor.TryRead(out _), Is.False);
        Assert.That(editor.ApplyTableEdit("edit", 0, "DefaultValue", "4300"), Is.True);
        Assert.That(editor.ApplyTableEdit("edit", 0, "Description", "Prepare"), Is.True);
        Assert.That(editor.TryRead(out var saved), Is.True);
        Assert.That(saved.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(4300));
        Assert.That(saved.InjectionSuite.Parameters[0].Description, Is.EqualTo("Prepare"));
        return Task.CompletedTask;
    });

}
