using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class ProtocolRunConfigurationWindow : Window
{
    private readonly List<(TestParameterDefinition Parameter, CheckBox Override, ProtocolOperandEditor Editor)> parameters = [];
    private readonly ListBox issueList = new() { MaxHeight = 160, Visibility = Visibility.Collapsed };
    private readonly TestCaseDefinition definition;
    private readonly CanDatabase database;
    private readonly string dbcHash;
    private readonly Button start;
    private readonly Grid outputControls;
    private readonly StackPanel parameterControls;
    private CancellationTokenSource? validationCancellation;
    private bool closed;
    internal bool IsValidating => validationCancellation is not null;
    public IReadOnlyList<TestCaseIssue> Issues { get; private set; } = [];
    internal FrameworkElement? IssueFocusTarget { get; private set; }
    public TextBox OutputBox { get; } = ProtocolTestUi.Box();
    public IReadOnlyDictionary<string, TestOperand> Overrides { get; private set; } = new Dictionary<string, TestOperand>();
    public string ResultDirectory { get; private set; } = string.Empty;

    public ProtocolRunConfigurationWindow(TestCaseDefinition definition, IReadOnlyList<ProtocolSignalChoice> signals, string suggestedRoot,
        CanDatabase database, string dbcHash, OnlineProtocolConfigurationContext? online = null)
    {
        this.definition = TestCaseSnapshot.Detach(definition);
        this.database = database; this.dbcHash = dbcHash;
        onlineContext = online;
        Width = 640; Height = 550; MinWidth = 520; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Test.RunConfiguration");
        if (online is not null) { Height = 740; SetResourceReference(TitleProperty, "Test.Online.Configuration"); }
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        ProtocolTestUi.WrapIssues(issueList);
        var layout = new DockPanel { Margin = new(16) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true;
        start = ProtocolTestUi.Button("Test.Run", ButtonIcon.Play); start.IsDefault = true;
        start.Click += async (_, _) =>
        {
            try { if (await ValidateConfigurationAsync() && !closed) DialogResult = true; }
            catch (Exception exception)
            {
                if (!closed) MessageBox.Show(this, ProtocolTestUi.Format("Test.CommandFailed", exception.Message), Title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        commands.Children.Add(cancel); commands.Children.Add(start); DockPanel.SetDock(commands, Dock.Bottom); layout.Children.Add(commands);
        DockPanel.SetDock(issueList, Dock.Bottom); layout.Children.Add(issueList);
        issueList.SelectionChanged += (_, _) => { if (issueList.SelectedItem is ProtocolIssueRow row) FocusIssue(row.Issue); };
        var root = outputControls = new Grid { Margin = new(0, 0, 0, 16) };
        root.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); root.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        OutputBox.Text = suggestedRoot; root.Children.Add(OutputBox);
        var browse = ProtocolTestUi.Button("Test.OutputFolder", ButtonIcon.Folder); Grid.SetColumn(browse, 1); root.Children.Add(browse);
        browse.Click += (_, _) => { var dialog = new OpenFolderDialog(); if (dialog.ShowDialog(this) == true) OutputBox.Text = dialog.FolderName; };
        DockPanel.SetDock(root, Dock.Top); layout.Children.Add(root);
        var body = parameterControls = new StackPanel();
        if (online is not null) BuildOnlineControls(body);
        if (this.definition.Parameters.Count > 0) body.Children.Add(ProtocolTestUi.Label("Test.RunOverrides"));
        foreach (var parameter in this.definition.Parameters)
        {
            var row = new Grid { Margin = new(0, 12, 0, 0) };
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new(180) });
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(parameter.Unit) ? parameter.Name : $"{parameter.Name} ({parameter.Unit})",
                FontSize = TextPresentation.BodySize, Foreground = TextPresentation.BodyBrush, TextWrapping = TextWrapping.Wrap
            });
            if (parameter.Type != TestParameterType.DbcEnum)
                labels.Children.Add(new TextBlock
                {
                    Text = ProtocolTestUi.Format("Test.OverrideRange", parameter.Minimum?.ToString() ?? "--", parameter.Maximum?.ToString() ?? "--", parameter.Unit),
                    FontSize = TextPresentation.CaptionSize, Foreground = TextPresentation.MutedBrush, TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 0)
                });
            row.Children.Add(labels);
            var check = new CheckBox { MinWidth = 16, MinHeight = 20, Margin = new(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var overrideLabel = ProtocolTestUi.Text("Test.RunOverrides") + ": " + parameter.Name;
            check.ToolTip = overrideLabel; AutomationProperties.SetName(check, overrideLabel);
            var editor = new ProtocolOperandEditor(parameter.DefaultValue, parameter.Type,
                signals.FirstOrDefault(s => s.Reference == parameter.EnumSignal), [], false) { IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
            check.Checked += (_, _) => editor.IsEnabled = true; check.Unchecked += (_, _) => editor.IsEnabled = false;
            Grid.SetColumn(check, 1); row.Children.Add(check); Grid.SetColumn(editor, 2); row.Children.Add(editor);
            body.Children.Add(row); parameters.Add((parameter, check, editor));
        }
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = layout;
        Closed += (_, _) =>
        {
            closed = true; validationCancellation?.Cancel();
            if (DialogResult != true) { ResultDirectory = string.Empty; Overrides = new Dictionary<string, TestOperand>(); OnlineRequest = null; }
        };
    }
    public async Task<bool> ValidateConfigurationAsync()
    {
        if (closed || IsValidating) return false;
        using var cancellation = new CancellationTokenSource(); validationCancellation = cancellation;
        ResultDirectory = string.Empty;
        Overrides = new Dictionary<string, TestOperand>();
        OnlineRequest = null;
        start.IsEnabled = outputControls.IsEnabled = parameterControls.IsEnabled = false;
        try
        {
            var output = OutputBox.Text;
            if (!CaptureOnlineRequest(out var online)) return false;
            var values = new Dictionary<string, TestOperand>(StringComparer.Ordinal);
            foreach (var (parameter, check, editor) in parameters)
            {
                if (check.IsChecked != true) continue;
                if (!editor.TryRead(out var operand)) { ShowIssues([new("VALUE_INVALID", null, $"ParameterOverrides[{parameter.Name}]")]); return false; }
                if (!values.TryAdd(parameter.Name, operand)) { ShowIssues([new("PARAMETER_DUPLICATE", null, $"ParameterOverrides[{parameter.Name}]")]); return false; }
            }
            // Capture controls first; then allow their disabled state and Cancel to be processed before CPU work.
            await Task.Yield();
            var validationDefinition = online?.SelectedRuleIds is { } selected ? definition with
            { Rules = definition.Rules.Select(rule => rule with { Enabled = rule.Enabled && selected.Contains(rule.Id) }).ToArray() } : definition;
            var issues = await Task.Run(() => ProtocolRunConfigurationValidator.Validate(validationDefinition, database, dbcHash, values), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (closed) return false;
            if (issues.Count > 0) { ShowIssues(issues); return false; }
            try
            {
                if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException();
                var root = Path.GetFullPath(output);
                ResultDirectory = Path.Combine(root, "run-" + Guid.NewGuid().ToString("N"));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            { ShowIssues([new("OUTPUT_DIRECTORY_INVALID", null, "OutputDirectory")]); return false; }
            Overrides = new System.Collections.ObjectModel.ReadOnlyDictionary<string, TestOperand>(values);
            OnlineRequest = online is null ? null : online with { ResultDirectory = ResultDirectory, ParameterOverrides = Overrides };
            ShowIssues([]); return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return false; }
        finally
        {
            validationCancellation = null;
            if (!closed)
            {
                start.IsEnabled = outputControls.IsEnabled = parameterControls.IsEnabled = true;
                if (issueList.SelectedItem is ProtocolIssueRow row) FocusIssue(row.Issue);
            }
        }
    }
    internal (CheckBox Enabled, ProtocolOperandEditor Editor) ParameterControl(string name)
    {
        var entry = parameters.First(p => p.Parameter.Name == name); return (entry.Override, entry.Editor);
    }
    private void ShowIssues(IReadOnlyList<TestCaseIssue> issues)
    {
        Issues = issues; IssueFocusTarget = null;
        issueList.ItemsSource = issues.Select(i => new ProtocolIssueRow(i)).ToArray();
        issueList.Visibility = issues.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        issueList.SelectedIndex = issues.Count == 0 ? -1 : 0;
    }
    private void FocusIssue(TestCaseIssue issue)
    {
        if (OnlineIssueTarget(issue.FieldPath) is { } onlineTarget)
        { IssueFocusTarget = onlineTarget; onlineTarget.BringIntoView(); onlineTarget.Focus(); return; }
        if (issue.FieldPath == "OutputDirectory") { IssueFocusTarget = OutputBox; OutputBox.Focus(); return; }
        for (var i = 0; i < parameters.Count; i++)
        {
            var (parameter, check, editor) = parameters[i];
            var associated = issue.FieldPath == $"ParameterOverrides[{parameter.Name}]" || issue.FieldPath.StartsWith($"Parameters[{i}]", StringComparison.Ordinal);
            if (!associated && issue.RuleId is { } id && definition.Rules.FirstOrDefault(r => r.Id == id) is { } rule)
            {
                var operands = new[] { ("HoldMilliseconds", rule.HoldMilliseconds), ("ResponseMilliseconds", rule.ResponseMilliseconds),
                    ("ContinuousMilliseconds", rule.ContinuousMilliseconds), ("Trigger.Value", rule.Trigger.Value), ("Trigger.Tolerance", rule.Trigger.Tolerance),
                    ("Target.Value", rule.Target.Value), ("Target.Tolerance", rule.Target.Tolerance) }
                    .Concat(rule.Preconditions.SelectMany((c, index) => new (string, TestOperand?)[] { ($"Preconditions[{index}].Value", c.Value), ($"Preconditions[{index}].Tolerance", c.Tolerance) }));
                associated = operands.Any(p => p.Item1 == issue.FieldPath && p.Item2?.Parameter == parameter.Name);
            }
            if (!associated) continue;
            IssueFocusTarget = check.IsChecked == true ? parameter.Type == TestParameterType.DbcEnum ? editor.EnumBox : editor.NumberBox : check;
            IssueFocusTarget.BringIntoView(); IssueFocusTarget.Focus(); return;
        }
    }
}
