using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CanDataAnalyse.App.Windowing;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private static readonly string[] AuthoringSections = ["基本信息", "测试前准备", "准备状态检查", "正式测试注入", "并行响应检查"];

    internal NativeInjectionAuthoringView.Snapshot BuildAuthoringSnapshot()
    {
        var definition = Workspace.Document.Definition;
        var tests = definition.InjectionSuite?.Tests ?? [];
        var index = Array.FindIndex(tests.ToArray(), item => item.Id == InjectionEditor?.SelectedTestId);
        var current = index < 0 ? null : tests[index];
        return new(index,
            tests.Select(item => new NativeInjectionAuthoringView.Case(item.Name, item.Enabled, item.Preparation.Count, item.Steps.Count,
                item.Draft is not null && item.Steps.Count == 0)).ToArray(),
            current?.Name, current?.Enabled,
            current is null ? "" : Operand(current.PreparationTimeoutMilliseconds, "ms"),
            current is null ? [] : new[]
            {
                current.Preparation.Select((step, i) => new[] { (i + 1).ToString(), BmsInjectionDesignUi.Parameter(step.ParameterId), StepValue(step) }).ToArray(),
                current.PreparationConditions.Select((check, i) => new[] { (i + 1).ToString(), check.Signal?.SignalName ?? "未选择信号",
                    Comparison(check) }).ToArray(),
                current.Steps.Select((step, i) => new[] { (i + 1).ToString(), BmsInjectionDesignUi.Parameter(step.ParameterId), StepValue(step),
                    i == 0 ? "—" : Operand(step.DelayAfterPreviousMilliseconds, "ms") }).ToArray(),
                current.Responses.Select((response, i) =>
                    new[] { (i + 1).ToString(), response.Target.Signal?.SignalName ?? "未选择信号", Comparison(response.Target),
                        (response.RequireContinuousHold ? "保持 " : "") + Operand(response.ResponseMilliseconds, "ms"),
                        Trigger(current.Steps, response.TriggerStepId),
                        response.RequireContinuousHold ? "—" : !response.UseTimingTolerance ? "未启用" : response.TimingToleranceMilliseconds is { } tolerance
                            ? ProtocolTestUi.Numeric(tolerance) + " ms" : "自动（DBC 周期 × 2，无周期时 200 ms）" }).ToArray(),
            }, current?.Draft);
        string Comparison(TestSignalCondition condition)
        {
            var unit = condition.Signal?.Unit ?? "";
            var value = Operand(condition.Value, unit);
            var name = ProtocolTestUi.Text("Test.Compare." + condition.Comparison);
            return condition.Comparison is TestComparison.Inside or TestComparison.Outside
                ? $"{name} [{value}, {Operand(condition.UpperValue, unit)}]" : $"{name} {value}";
        }
        static string Trigger(IReadOnlyList<TestInjectionStep> steps, Guid id)
        {
            var index = Array.FindIndex(steps.ToArray(), step => step.Id == id);
            return index < 0 ? "未选择有效步骤" : $"{index + 1}. {BmsInjectionDesignUi.Parameter(steps[index].ParameterId)}";
        }
        static string Literal(TestOperand? value, string unit) =>
            value?.Enumeration is { } choice ? choice.Name : value?.Number is { } number ? (ProtocolTestUi.Numeric(number) + " " + unit).Trim() : "—";
        string Operand(TestOperand? value, string unit)
        {
            if (value?.Parameter is not { } name) return Literal(value, unit);
            var parameter = definition.Parameters.FirstOrDefault(p => p.Name == name);
            return parameter is null ? $"${name}（未定义）" :
                $"${name}（默认：{Literal(parameter.DefaultValue, parameter.Unit)}）";
        }
        string StepValue(TestInjectionStep step)
        {
            if (step.Operation != TestInjectionOperation.Set) return "取消注入";
            if (step.Value?.Parameter is { } name)
            {
                var parameter = definition.InjectionSuite?.Parameters.FirstOrDefault(p => p.Name == name);
                return parameter is null ? $"${name}（未定义）" :
                    $"${name}（默认：{($"{parameter.DefaultValue} {parameter.Unit}").TrimEnd()}）";
            }
            return step.Value?.RawBytes is { } bytes ? BmsInjectionDesignUi.ExternalValueText(bytes) :
            (BmsInjectionDesignUi.ValueText(step.ParameterId, step.Value?.PhysicalValue) + " " + BmsInjectionDesignUi.ValueUnit(step.ParameterId)).Trim();
        }
    }

    private bool ApplyAuthoringCommand(string action, int row, int section)
    {
        if (IsClosed || busy || Workspace.IsRunning || InjectionEditor is not { } editor) return false;
        // The section editor is also the recovery path for an invalid restored draft.
        if (action != "section" && !CommitEditors()) return false;
        var tests = Workspace.Document.Definition.InjectionSuite!.Tests;
        if (action == "add") { editor.AuthoringCommand(action); return true; }
        if (row < 0 || row >= tests.Count) return false;
        if (action == "select") return editor.SelectTest(tests[row].Id);
        // Commands may act only on the case already confirmed by the host.
        if (editor.SelectedTestId != tests[row].Id) return false;
        if (action != "section") { editor.AuthoringCommand(action); return true; }
        if (section < 0 || section >= AuthoringSections.Length) return false;
        var id = tests[row].Id;
        EditAuthoringSection(id, section);
        return true;
    }

    internal static int AuthoringSectionForIssue(string path) =>
        path.Contains(".PreparationConditions[", StringComparison.Ordinal) || path.EndsWith(".PreparationTimeoutMilliseconds", StringComparison.Ordinal) ? 2 :
        path.Contains(".Preparation[", StringComparison.Ordinal) ? 1 :
        path.Contains(".Steps[", StringComparison.Ordinal) ? 3 :
        path.Contains(".Response", StringComparison.Ordinal) ? 4 : 0;

    private void EditAuthoringSection(Guid id, int section, string? issuePath = null)
    {
        if (IsClosed || busy || Workspace.IsRunning) return;
        var original = Workspace.Document.Definition;
        if (original.InjectionSuite?.Tests.FirstOrDefault(test => test.Id == id) is not { } item) return;
        var testIndex = Array.FindIndex(original.InjectionSuite.Tests.ToArray(), test => test.Id == id);
        var pendingRecovery = CapturePendingRecoveryFields()
            .Where(field => !BelongsToSection(field.Key, testIndex, section))
            .ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
        var staged = new BmsInjectionSuiteEditor(original, Workspace.Signals, id);
        if (InjectionEditor is { } current)
            staged.RestoreRecovery(current.CaptureRecoveryFields());
        if (issuePath is not null) staged.SelectIssueRow(issuePath, section);
        var fields = staged.TakeSection(section);
        var owner = HostWindow;
        var work = WindowMonitorWorkArea.GetForWindow(new WindowInteropHelper(owner).Handle,
            PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity, SystemParameters.WorkArea);
        var dialog = new Window
        {
            Title = AuthoringSections[section], Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(section == 0 ? 560 : 800, Math.Max(1, work.Width - 24)),
            Height = Math.Min(section == 0 ? 330 : 600, Math.Max(1, work.Height - 24)),
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, UseLayoutRounding = true, Background = Brushes.White
        };
        ProtocolTestUi.AttachFallback(dialog);
        BmsInjectionDesignUi.AttachAuthoringStyles(dialog);
        var panel = new DockPanel();
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);
        var header = new StackPanel { Margin = new(16, 12, 16, 14) };
        header.Children.Add(new TextBlock { Text = item.Name, FontSize = 12, Foreground = Brushes.DimGray, TextTrimming = TextTrimming.CharacterEllipsis });
        header.Children.Add(new TextBlock { Text = dialog.Title, FontSize = 22, Margin = new(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
        var footer = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 2, Height = 56 };
        var cancel = ActionButton("取消", "InjectionAuthoringSecondary"); cancel.IsCancel = true;
        var save = ActionButton("保存用例", "InjectionAuthoringPrimary"); save.IsDefault = true;
        footer.Children.Add(cancel); footer.Children.Add(save);
        DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer);
        var error = new TextBlock { Foreground = Brushes.Firebrick, Margin = new(16, 8, 16, 8), TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed };
        DockPanel.SetDock(error, Dock.Bottom); panel.Children.Add(error);
        var body = new StackPanel();
        body.Children.Add(fields);
        var note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60,
            Text = section switch { 1 => item.Draft?.Preparation, 2 => item.Draft?.InitialState,
                3 => item.Draft?.Input, 4 => item.Draft?.Verification, _ => null } ?? "" };
        if (section > 0)
        {
            body.Children.Add(new Label { Content = "阶段说明（可选）", Target = note });
            body.Children.Add(note);
            var clear = new Button { Content = "删除说明", HorizontalAlignment = HorizontalAlignment.Left };
            clear.Click += (_, _) => note.Clear();
            body.Children.Add(clear);
        }
        panel.Children.Add(new ScrollViewer { Content = body, Padding = new(16, 0, 16, 4), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        dialog.Content = panel;
        dialog.Loaded += (_, _) =>
        {
            if (issuePath is not null) staged.FocusSectionIssue(issuePath, section);
            else fields.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        save.Click += (_, _) =>
        {
            if (!staged.TryRead(out var suite) || suite is null) { error.Text = "请检查本节输入，未保存。"; error.Visibility = Visibility.Visible; return; }
            if (section > 0)
            {
                var old = item.Draft ?? new TestInjectionDraft("", "", "", "");
                var value = note.Text.Trim();
                var updated = section switch { 1 => old with { Preparation = value }, 2 => old with { InitialState = value },
                    3 => old with { Input = value }, _ => old with { Verification = value } };
                var empty = new[] { updated.Preparation, updated.InitialState, updated.Input, updated.Verification }.All(string.IsNullOrWhiteSpace);
                suite = suite with { Tests = suite.Tests.Select(t => t.Id == id ? t with { Draft = empty ? null : updated } : t).ToArray() };
            }
            Workspace.Document.Edit(original with { InjectionSuite = suite });
            dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() == true)
        {
            RefreshDefinition();
            RestorePendingRecoveryFields(pendingRecovery);
        }

        static Button ActionButton(string text, string style)
        {
            var button = new Button { Content = text, Padding = new(16, 0, 16, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left };
            button.SetResourceReference(FrameworkElement.StyleProperty, style);
            return button;
        }

        static bool BelongsToSection(string path, int index, int editedSection)
        {
            var prefix = $"InjectionSuite.Tests[{index}]";
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            return editedSection switch
            {
                1 => path.StartsWith(prefix + ".Preparation[", StringComparison.Ordinal),
                2 => path.StartsWith(prefix + ".PreparationConditions[", StringComparison.Ordinal) ||
                     path == prefix + ".PreparationTimeoutMilliseconds",
                3 => path.StartsWith(prefix + ".Steps[", StringComparison.Ordinal),
                4 => path.StartsWith(prefix + ".Responses[", StringComparison.Ordinal),
                _ => false,
            };
        }
    }
}
