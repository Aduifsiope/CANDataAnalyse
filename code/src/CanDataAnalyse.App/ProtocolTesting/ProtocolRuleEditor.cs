using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolRuleEditor : UserControl
{
    public TextBox NameBox { get; }
    public TextBox DescriptionBox { get; }
    public CheckBox EnabledBox { get; } = new();
    public ProtocolConditionEditor TriggerEditor { get; }
    public ProtocolConditionEditor TargetEditor { get; }
    public ProtocolOperandEditor HoldEditor { get; }
    public ProtocolOperandEditor ResponseEditor { get; }
    public ProtocolOperandEditor ContinuousEditor { get; }
    public ComboBox InitialBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestInitialConditionHandling>(), "Test.Initial.");
    public ComboBox AssertionBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestAssertionMode>(), "Test.Assertion.");
    public ComboBox SatisfactionBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestResponseSatisfaction>(), "Test.Response.");
    public ComboBox RetriggerBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestRetriggerPolicy>(), "Test.Retrigger.");
    private readonly TestRuleDefinition original;
    private readonly List<ProtocolConditionEditor> preconditions = [];
    private readonly StackPanel preconditionBody = new();
    private readonly StackPanel timedBody = new();
    private readonly Grid continuousRow;
    private readonly IReadOnlyList<ProtocolSignalChoice> signals;
    private readonly IReadOnlyList<TestParameterDefinition> parameters;
    public event EventHandler? Edited;
    public Guid RuleId => original.Id;

    public ProtocolRuleEditor(TestRuleDefinition rule, IReadOnlyList<ProtocolSignalChoice> signals,
        IReadOnlyList<TestParameterDefinition> parameters)
    {
        original = rule; this.signals = signals; this.parameters = parameters;
        NameBox = ProtocolTestUi.Box(rule.Name);
        DescriptionBox = ProtocolTestUi.Box(rule.Description); DescriptionBox.AcceptsReturn = true; DescriptionBox.TextWrapping = TextWrapping.Wrap;
        DescriptionBox.MinHeight = 60; DescriptionBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        EnabledBox.IsChecked = rule.Enabled; EnabledBox.SetResourceReference(ContentControl.ContentProperty, "Test.Enabled");
        InitialBox.SelectedValue = rule.InitialCondition; AssertionBox.SelectedValue = rule.AssertionMode;
        SatisfactionBox.SelectedValue = rule.ResponseSatisfaction ?? TestResponseSatisfaction.ReceiveExpectedValue;
        RetriggerBox.SelectedValue = rule.RetriggerPolicy ?? TestRetriggerPolicy.Independent;
        TriggerEditor = new(rule.Trigger, signals, parameters); TargetEditor = new(rule.Target, signals, parameters);
        HoldEditor = new(rule.HoldMilliseconds, TestParameterType.Duration, null, parameters);
        ResponseEditor = new(rule.ResponseMilliseconds ?? TestOperand.Numeric(100), TestParameterType.Duration, null, parameters);
        ContinuousEditor = new(rule.ContinuousMilliseconds ?? TestOperand.Numeric(20), TestParameterType.Duration, null, parameters);
        var body = new StackPanel { Margin = new(12) };
        body.Children.Add(ProtocolTestUi.Row("Test.RuleName", NameBox));
        body.Children.Add(EnabledBox);
        body.Children.Add(ProtocolTestUi.Row("Test.Description", DescriptionBox));
        body.Children.Add(Heading("Test.Trigger")); body.Children.Add(TriggerEditor);
        body.Children.Add(ProtocolTestUi.Row("Test.InitialCondition", InitialBox));
        body.Children.Add(ProtocolTestUi.Row("Test.TriggerHold", HoldEditor));
        body.Children.Add(Heading("Test.Preconditions")); body.Children.Add(preconditionBody);
        foreach (var condition in rule.Preconditions) AddPrecondition(condition, false);
        var add = ProtocolTestUi.Button("Test.AddPrecondition", ButtonIcon.Add);
        add.Click += (_, _) => AddPrecondition(new(), true); body.Children.Add(add);
        body.Children.Add(Heading("Test.Target")); body.Children.Add(TargetEditor);
        body.Children.Add(ProtocolTestUi.Row("Test.AssertionMode", AssertionBox));
        timedBody.Children.Add(ProtocolTestUi.Row("Test.ResponseLimit", ResponseEditor));
        timedBody.Children.Add(ProtocolTestUi.Row("Test.ResponseSatisfaction", SatisfactionBox));
        timedBody.Children.Add(ProtocolTestUi.Row("Test.RetriggerPolicy", RetriggerBox));
        body.Children.Add(timedBody);
        continuousRow = ProtocolTestUi.Row("Test.ContinuousDuration", ContinuousEditor); body.Children.Add(continuousRow);
        Content = body; RefreshMode();
        foreach (var editor in new[] { TriggerEditor, TargetEditor }) editor.Edited += Notify;
        foreach (var editor in new[] { HoldEditor, ResponseEditor, ContinuousEditor }) editor.Edited += Notify;
        NameBox.TextChanged += (_, _) => Notify(this, EventArgs.Empty); DescriptionBox.TextChanged += (_, _) => Notify(this, EventArgs.Empty);
        EnabledBox.Checked += (_, _) => Notify(this, EventArgs.Empty); EnabledBox.Unchecked += (_, _) => Notify(this, EventArgs.Empty);
        foreach (var box in new[] { InitialBox, SatisfactionBox, RetriggerBox }) box.SelectionChanged += (_, _) => Notify(this, EventArgs.Empty);
        AssertionBox.SelectionChanged += (_, _) => { RefreshMode(); Notify(this, EventArgs.Empty); };
    }
    public bool TryRead(out TestRuleDefinition rule, IDictionary<string, string>? recovery = null, string path = "")
    {
        rule = original;
        if (!TriggerEditor.TryRead(out var trigger, recovery, path + ".Trigger") || !TargetEditor.TryRead(out var target, recovery, path + ".Target") ||
            !HoldEditor.TryRead(out var hold, recovery, path + ".HoldMilliseconds")) return false;
        var conditions = new List<TestSignalCondition>();
        for (var i = 0; i < preconditions.Count; i++)
        { if (!preconditions[i].TryRead(out var condition, recovery, path + $".Preconditions[{i}]")) return false; conditions.Add(condition); }
        var mode = AssertionBox.SelectedValue is TestAssertionMode value ? value : original.AssertionMode;
        TestOperand? response = null, continuous = null;
        if (mode == TestAssertionMode.TimedResponse) { if (!ResponseEditor.TryRead(out response, recovery, path + ".ResponseMilliseconds")) return false; }
        if (mode == TestAssertionMode.ContinuousHold) { if (!ContinuousEditor.TryRead(out continuous, recovery, path + ".ContinuousMilliseconds")) return false; }
        rule = original with
        {
            Name = NameBox.Text, Description = DescriptionBox.Text, Enabled = EnabledBox.IsChecked == true,
            Trigger = trigger, Target = target, HoldMilliseconds = hold, Preconditions = conditions.AsReadOnly(),
            InitialCondition = (TestInitialConditionHandling)InitialBox.SelectedValue, AssertionMode = mode,
            ResponseMilliseconds = response, ContinuousMilliseconds = continuous,
            ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? (TestResponseSatisfaction)SatisfactionBox.SelectedValue : null,
            RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? (TestRetriggerPolicy)RetriggerBox.SelectedValue : null
        };
        return true;
    }
    public void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    {
        TriggerEditor.RestoreRecovery(fields, path + ".Trigger"); TargetEditor.RestoreRecovery(fields, path + ".Target");
        HoldEditor.RestoreRecovery(fields, path + ".HoldMilliseconds"); ResponseEditor.RestoreRecovery(fields, path + ".ResponseMilliseconds");
        ContinuousEditor.RestoreRecovery(fields, path + ".ContinuousMilliseconds");
        for (var i = 0; i < preconditions.Count; i++) preconditions[i].RestoreRecovery(fields, path + $".Preconditions[{i}]");
    }
    public void RefreshLanguage()
    {
        ProtocolTestUi.RefreshChoices(this); TriggerEditor.Refresh(); TargetEditor.Refresh();
        foreach (var editor in preconditions) editor.Refresh();
    }
    public void FocusIssue(string path)
    {
        if (path.StartsWith("Trigger.", StringComparison.Ordinal)) { TriggerEditor.FocusIssue(path[8..]); return; }
        if (path.StartsWith("Target.", StringComparison.Ordinal)) { TargetEditor.FocusIssue(path[7..]); return; }
        if (ProtocolTestUi.FieldIndex(path, "Preconditions", out var index) && index < preconditions.Count)
        {
            var end = path.IndexOf(']') + 1;
            preconditions[index].FocusIssue(end < path.Length && path[end] == '.' ? path[(end + 1)..] : "Signal"); return;
        }
        if (path.StartsWith("HoldMilliseconds", StringComparison.Ordinal)) { HoldEditor.FocusValue(); return; }
        if (path.StartsWith("ContinuousMilliseconds", StringComparison.Ordinal)) { ContinuousEditor.FocusValue(); return; }
        if (path.StartsWith("ResponseMilliseconds", StringComparison.Ordinal)) { ResponseEditor.FocusValue(); return; }
        FrameworkElement field = path == "InitialCondition" ? InitialBox : path == "RetriggerPolicy" ? RetriggerBox :
            path == "ResponseSatisfaction" ? SatisfactionBox : path is "AssertionMode" or "Response" ? AssertionBox : path == "Enabled" ? EnabledBox : NameBox;
        field.BringIntoView(); field.Focus();
    }
    private void AddPrecondition(TestSignalCondition condition, bool notify)
    {
        var editor = new ProtocolConditionEditor(condition, signals, parameters);
        var panel = new StackPanel { Margin = new(0, 0, 0, 12) };
        var remove = ProtocolTestUi.Button("Test.RemovePrecondition", ButtonIcon.Delete);
        remove.HorizontalAlignment = HorizontalAlignment.Right;
        remove.Click += (_, _) => { preconditions.Remove(editor); preconditionBody.Children.Remove(panel); Notify(this, EventArgs.Empty); };
        editor.Edited += Notify;
        panel.Children.Add(editor); panel.Children.Add(remove);
        preconditions.Add(editor); preconditionBody.Children.Add(panel);
        if (notify) Notify(this, EventArgs.Empty);
    }
    private void RefreshMode()
    {
        timedBody.Visibility = AssertionBox.SelectedValue is TestAssertionMode.TimedResponse ? Visibility.Visible : Visibility.Collapsed;
        continuousRow.Visibility = AssertionBox.SelectedValue is TestAssertionMode.ContinuousHold ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Notify(object? sender, EventArgs e) => Edited?.Invoke(this, EventArgs.Empty);
    private static TextBlock Heading(string key)
    {
        var heading = ProtocolTestUi.Label(key); heading.FontSize = TextPresentation.SectionSize;
        heading.FontWeight = FontWeights.SemiBold; heading.Foreground = TextPresentation.HeadingBrush; heading.Margin = new(0, 18, 0, 12); return heading;
    }
}
