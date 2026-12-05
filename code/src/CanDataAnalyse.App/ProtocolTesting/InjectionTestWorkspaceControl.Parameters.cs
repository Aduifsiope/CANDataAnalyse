using System.Globalization;
using System.Windows;
using CanDataAnalyse.Core.ProtocolTesting;
using Cell = CanDataAnalyse.App.ProtocolTesting.NativeParameterTable.Cell;
using Choice = CanDataAnalyse.App.ProtocolTesting.NativeParameterTable.Choice;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    internal NativeInjectionAuthoringView? NativeAuthoring { get; private set; }
    internal NativeParameterTable? NativeInjectionParameters { get; private set; }
    internal NativeParameterTable? NativeBusinessParameters { get; private set; }

    private void RefreshNativeDesign(bool rebuild = false)
    {
        if (InjectionEditor is null) return;
        NativeAuthoring ??= new(BuildAuthoringSnapshot, ApplyAuthoringCommand);
        NativeInjectionParameters ??= new("注入值参数",
            [new("Name", "参数名称", 1.3), new("DefaultValue", "默认值", 1), new("Unit", "单位", .7),
                new("Minimum", "最小值", 1), new("Maximum", "最大值", 1), new("Description", "说明", 2)],
            () => InjectionParametersEditor?.ParameterRows() ?? [], ApplyInjectionParameterChange,
            () => InjectionParametersEditor?.EditFailureReason);
        NativeBusinessParameters ??= new("判断与时间参数",
            [new("Name", "参数名称", 1.2), new("Type", "类型", 1), new("EnumSignal", "DBC 枚举信号", 1.5),
                new("DefaultValue", "默认值", 1), new("Unit", "单位", .65), new("Minimum", "最小值", .8),
                new("Maximum", "最大值", .8), new("Description", "说明", 1.5)],
            BusinessParameterRows, ApplyBusinessParameterChange, () => businessParameterFailure);
        NativeInjectionAuthoringHost.Content = NativeAuthoring;
        NativeInjectionParametersHost.Content = NativeInjectionParameters;
        NativeBusinessParametersHost.Content = NativeBusinessParameters;
        NativeAuthoring.Refresh(); NativeInjectionParameters.Refresh(rebuild); NativeBusinessParameters.Refresh(rebuild);
    }

    private bool ApplyInjectionParameterChange(string action, int row, string field, string value)
    {
        if (IsClosed || busy || Workspace.IsRunning || InjectionParametersEditor?.ApplyTableEdit(action, row, field, value) != true) return false;
        NativeAuthoring?.Refresh();
        return true;
    }

    private ProtocolSignalChoice[] EnumSignalChoices() => Workspace.Signals.Where(choice => choice.IsEnum).ToArray();
    private string? businessParameterFailure;

    private Dictionary<string, string> BusinessParameterDraftErrors()
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        parameterEditor?.TryRead(out _, raw);
        return raw;
    }

    internal Cell[][] BusinessParameterRows()
    {
        var invalid = new Dictionary<string, string>(StringComparer.Ordinal);
        TestParameterDefinition? draft = null;
        if (parameterEditor is { } editor && editor.TryRead(out var edited, invalid))
            draft = edited;
        var signals = EnumSignalChoices();
        string Number(double? value) => value?.ToString("R", CultureInfo.CurrentCulture) ?? "";
        var types = Enum.GetValues<TestParameterType>().Select(t =>
            new Choice(ProtocolTestUi.Text("Test.ParameterType." + t), t.ToString())).ToArray();
        return Workspace.Document.Definition.Parameters.Select((p, row) =>
            {
                if (row == selectedParameter && draft is not null) p = draft;
                var enumType = p.Type == TestParameterType.DbcEnum;
                var signalIndex = Array.FindIndex(signals, s => s.Reference == p.EnumSignal);
                var signalOptions = signals.Select((s, i) => new Choice(s.ToString(), i.ToString(CultureInfo.InvariantCulture)))
                    .Prepend(new(p.EnumSignal is not null && signalIndex < 0 ? "待修正引用" : "未选择", "")).ToArray();
                var enumOptions = (signalIndex >= 0 ? signals[signalIndex].Signal.ValueDescriptions : []).Select(item =>
                    new Choice($"{item.Text} ({item.RawValue})", item.RawValue.ToString(CultureInfo.InvariantCulture))).Prepend(new("未选择", "")).ToArray();
                Cell Draft(string field, Cell normal) =>
                    row == selectedParameter && invalid.TryGetValue("." + field, out var text)
                        ? normal with { value = text, invalid = true } : normal;
                return new Cell[]
                {
                    new(p.Name), new(p.Type.ToString(), types),
                    new(signalIndex < 0 ? "" : signalIndex.ToString(CultureInfo.InvariantCulture), signalOptions, !enumType),
                    enumType ? new(p.DefaultValue.Enumeration?.RawValue.ToString(CultureInfo.InvariantCulture) ?? "", enumOptions) :
                        Draft("DefaultValue", new(Number(p.DefaultValue.Number))),
                    new(p.Unit, locked: p.Type != TestParameterType.Number),
                    Draft("Minimum", new(Number(p.Minimum), locked: enumType)),
                    Draft("Maximum", new(Number(p.Maximum), locked: enumType)), new(p.Description)
                };
            }).ToArray();
    }

    internal bool ApplyBusinessParameterChange(string action, int row, string field, string value)
    {
        businessParameterFailure = null;
        if (IsClosed || busy || Workspace.IsRunning) return false;
        var definition = Workspace.Document.Definition;
        var count = definition.Parameters.Count;
        if (action == "add") { AddParameter_Click(this, new RoutedEventArgs()); return count != Workspace.Document.Definition.Parameters.Count; }
        if (row < 0 || row >= count) return false;
        var currentName = definition.Parameters[row].Name;
        if ((action == "delete" || field == "Name" && value != currentName) &&
            FindBusinessParameterReference(definition, currentName) is { } reference)
        {
            businessParameterFailure = $"被用例「{reference}」引用，请先修改引用。";
            return false;
        }
        ParameterGrid.SelectedIndex = row;
        if (selectedParameter != row || parameterEditor is not { } editor) return false;
        if (action == "delete") { DeleteParameter_Click(this, new RoutedEventArgs()); return count != Workspace.Document.Definition.Parameters.Count; }
        switch (field)
        {
            case "Name": editor.NameBox.Text = value; break;
            case "Type" when Enum.TryParse<TestParameterType>(value, out var type) && Enum.IsDefined(type):
                editor.TypeBox.SelectedValue = type; break;
            case "EnumSignal" when editor.TypeBox.SelectedValue is TestParameterType.DbcEnum:
                var choices = EnumSignalChoices();
                if (!int.TryParse(value, out var index) || index < 0 || index >= choices.Length) return false;
                editor.EnumSignalBox.SelectedItem = choices[index]; break;
            case "DefaultValue" when editor.TypeBox.SelectedValue is TestParameterType.DbcEnum:
                if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw) ||
                    editor.EnumSignalBox.SelectedItem is not ProtocolSignalChoice signal) return false;
                var description = signal.Signal.ValueDescriptions.FirstOrDefault(item => item.RawValue == raw);
                if (description is null) return false;
                editor.SetEnumDefault(raw, description.Text);
                break;
            case "DefaultValue": editor.ValueEditor.NumberBox.Text = value; break;
            case "Unit" when editor.UnitBox.IsEnabled: editor.UnitBox.Text = value; break;
            case "Minimum" when editor.MinimumBox.IsEnabled: editor.MinimumBox.Text = value; break;
            case "Maximum" when editor.MaximumBox.IsEnabled: editor.MaximumBox.Text = value; break;
            case "Description": editor.DescriptionBox.Text = value; break;
            default: return false;
        }
        return CommitEditors();
    }

    internal static string? FindBusinessParameterReference(TestCaseDefinition definition, string name)
    {
        bool Uses(TestOperand? operand) => string.Equals(operand?.Parameter, name, StringComparison.Ordinal);
        bool Condition(TestSignalCondition condition) => Uses(condition.Value) || Uses(condition.UpperValue) || Uses(condition.Tolerance);
        foreach (var test in definition.InjectionSuite?.Tests ?? [])
        {
            if (Uses(test.PreparationTimeoutMilliseconds) || test.PreparationConditions.Any(Condition) ||
                test.Preparation.Concat(test.Steps).Any(step => Uses(step.DelayAfterPreviousMilliseconds)) ||
                test.Responses.Any(response => Uses(response.ResponseMilliseconds) || Condition(response.Target)))
                return test.Name;
        }
        return null;
    }
}
