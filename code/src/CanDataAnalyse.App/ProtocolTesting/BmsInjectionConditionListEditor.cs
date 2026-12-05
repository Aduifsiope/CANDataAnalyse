using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionConditionListEditor : UserControl
{
    private IReadOnlyList<TestSignalCondition> conditions;
    private readonly IReadOnlyList<ProtocolSignalChoice> signals;
    private IReadOnlyList<TestParameterDefinition> parameters;
    private readonly ContentControl details = new();
    private readonly ListBox list = new() { MinHeight = 30, MaxHeight = 100, Margin = new(0, 6, 0, 8) };
    private int selected = -1;
    private bool loading;
    internal ProtocolConditionEditor? Editor { get; private set; }
    internal event EventHandler? Edited;
    internal BmsInjectionConditionListEditor(IReadOnlyList<TestSignalCondition> conditions,
        IReadOnlyList<ProtocolSignalChoice> signals, IReadOnlyList<TestParameterDefinition> parameters)
    {
        this.conditions = conditions; this.signals = signals; this.parameters = parameters;
        BmsInjectionDesignUi.AttachAuthoringStyles(this);
        ListScrolling.EnableRecycling(list);
        list.BorderThickness = new(0);
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "InjectionAuthoringNavItem");
        var body = new StackPanel(); var commands = new WrapPanel();
        commands.Children.Add(BmsInjectionDesignUi.Command("AddCondition", ButtonIcon.Add, () =>
        {
            if (!TryRead(out _)) return; this.conditions = this.conditions.Append(new()).ToArray(); Refresh(this.conditions.Count - 1); Edited?.Invoke(this, EventArgs.Empty);
        }));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.Delete", ButtonIcon.Delete, () =>
        {
            if (selected < 0 || !TryRead(out _)) return; this.conditions = this.conditions.Where((_, i) => i != selected).ToArray(); Refresh(0); Edited?.Invoke(this, EventArgs.Empty);
        }));
        body.Children.Add(BmsInjectionDesignUi.CompactList(BmsInjectionDesignUi.Toolbar(commands)));
        body.Children.Add(BmsInjectionDesignUi.CompactList(list)); body.Children.Add(details); Content = body;
        list.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            var next = list.SelectedIndex;
            if (!ReadSelectedCondition(out _)) { loading = true; list.SelectedIndex = selected; loading = false; return; }
            Refresh(next);
        };
        Refresh(0);
    }
    internal void UpdateParameterDeclarations(IReadOnlyList<TestParameterDefinition> declarations)
    { parameters = declarations; Editor?.UpdateParameterDeclarations(parameters); }

    internal void SelectIssueRow(int index)
    {
        if (index >= 0 && index < conditions.Count) list.SelectedIndex = index;
    }

    internal bool TryRead(out IReadOnlyList<TestSignalCondition> result, IDictionary<string, string>? recovery = null, string path = "")
    {
        if (!ReadSelectedCondition(out result, recovery, path)) return false;
        if (recovery is null) UpdateList(selected);
        return true;
    }

    private bool ReadSelectedCondition(out IReadOnlyList<TestSignalCondition> result, IDictionary<string, string>? recovery = null, string path = "")
    {
        result = conditions;
        if (Editor is null || selected < 0) return true;
        if (!Editor.TryRead(out var condition, recovery, $"{path}[{selected}]")) return false;
        result = conditions = conditions.Select((c, i) => i == selected ? condition : c).ToArray();
        return true;
    }
    internal void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    {
        for (var i = 0; i < conditions.Count; i++) if (fields.Keys.Any(k => k.StartsWith($"{path}[{i}].", StringComparison.Ordinal))) { Refresh(i); break; }
        Editor?.RestoreRecovery(fields, $"{path}[{selected}]");
    }
    private void Refresh(int index)
    {
        selected = conditions.Count == 0 ? -1 : Math.Clamp(index, 0, conditions.Count - 1);
        UpdateList(selected);
        Build();
    }

    private void UpdateList(int index)
    {
        var labels = conditions.Select((c, i) => $"{i + 1}. " + (c.Signal?.SignalName ?? BmsInjectionDesignUi.Text("Condition"))).ToArray();
        var wasLoading = loading;
        loading = true;
        try
        {
            if (list.ItemsSource is not string[] current || !current.SequenceEqual(labels))
                list.ItemsSource = labels;
            list.SelectedIndex = index;
        }
        finally { loading = wasLoading; }
    }
    private void Build()
    {
        Editor = selected < 0 ? null : new(conditions[selected], signals, parameters, injectionForm: true);
        if (Editor is not null) Editor.Edited += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        details.Content = Editor;
    }
}
