using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolCaseSettingsWindow : Window
{
    public TextBox DescriptionBox { get; } = ProtocolTestUi.Box();
    public TextBox BeforeBox { get; } = ProtocolTestUi.Box(number: true);
    public TextBox AfterBox { get; } = ProtocolTestUi.Box(number: true);
    public TextBox RelativeDbcBox { get; } = ProtocolTestUi.Box();
    private readonly TextBlock error = new() { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly TestCaseDefinition original;
    public event EventHandler? Edited;
    internal bool HasChanges => DescriptionBox.Text != original.Description || BeforeBox.Text != ProtocolTestUi.Numeric(original.EvidenceBeforeMilliseconds) ||
        AfterBox.Text != ProtocolTestUi.Numeric(original.EvidenceAfterMilliseconds) || RelativeDbcBox.Text.Trim() != (original.Dbc?.RelativePath ?? string.Empty);
    public ProtocolCaseSettingsWindow(TestCaseDefinition definition, IReadOnlyDictionary<string, string>? recovery = null)
    {
        original = definition; Width = 660; Height = 480; MinWidth = 480; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; SetResourceReference(TitleProperty, "Test.CaseSettings");
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        DescriptionBox.Text = definition.Description; DescriptionBox.AcceptsReturn = true;
        DescriptionBox.TextWrapping = TextWrapping.Wrap; DescriptionBox.Height = 100; DescriptionBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        BeforeBox.Text = recovery?.GetValueOrDefault("EvidenceBeforeMilliseconds") ?? ProtocolTestUi.Numeric(definition.EvidenceBeforeMilliseconds);
        AfterBox.Text = recovery?.GetValueOrDefault("EvidenceAfterMilliseconds") ?? ProtocolTestUi.Numeric(definition.EvidenceAfterMilliseconds);
        RelativeDbcBox.Text = definition.Dbc?.RelativePath ?? string.Empty; RelativeDbcBox.IsEnabled = definition.Dbc is not null;
        var body = new DockPanel { Margin = new(18) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true;
        var apply = ProtocolTestUi.Button("Test.ApplySettings", ButtonIcon.Apply); apply.IsDefault = true;
        apply.Click += (_, _) => { if (TryRead(out _)) DialogResult = true; };
        commands.Children.Add(cancel); commands.Children.Add(apply); DockPanel.SetDock(commands, Dock.Bottom); body.Children.Add(commands);
        DockPanel.SetDock(error, Dock.Bottom); body.Children.Add(error);
        var fields = new StackPanel();
        fields.Children.Add(ProtocolTestUi.Row("Test.CaseId", new TextBox { Text = definition.Id.ToString(), IsReadOnly = true, BorderThickness = new(0), Padding = new(6) }));
        fields.Children.Add(ProtocolTestUi.Row("Test.Description", DescriptionBox));
        fields.Children.Add(ProtocolTestUi.Row("Test.EvidenceBefore", BeforeBox));
        fields.Children.Add(ProtocolTestUi.Row("Test.EvidenceAfter", AfterBox));
        fields.Children.Add(ProtocolTestUi.Row("Test.RelativeDbcPath", RelativeDbcBox));
        body.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); Content = body;
        foreach (var box in new[] { DescriptionBox, BeforeBox, AfterBox, RelativeDbcBox }) box.TextChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
    }
    public bool TryRead(out TestCaseDefinition definition)
    {
        definition = original;
        if (!ProtocolTestUi.Number(BeforeBox.Text, out _)) { Invalid(BeforeBox); return false; }
        if (!ProtocolTestUi.Number(AfterBox.Text, out _)) { Invalid(AfterBox); return false; }
        definition = ReadRecovery(original, new Dictionary<string, string>()); error.Text = string.Empty; return true;
    }
    internal TestCaseDefinition ReadRecovery(TestCaseDefinition basis, IDictionary<string, string> fields)
    {
        var before = basis.EvidenceBeforeMilliseconds; var after = basis.EvidenceAfterMilliseconds;
        if (ProtocolTestUi.Number(BeforeBox.Text, out var b)) before = b; else fields["EvidenceBeforeMilliseconds"] = BeforeBox.Text;
        if (ProtocolTestUi.Number(AfterBox.Text, out var a)) after = a; else fields["EvidenceAfterMilliseconds"] = AfterBox.Text;
        var relative = RelativeDbcBox.Text.Trim();
        return basis with { Description = DescriptionBox.Text, EvidenceBeforeMilliseconds = before, EvidenceAfterMilliseconds = after,
            Dbc = basis.Dbc is { } binding ? binding with { RelativePath = relative.Length == 0 ? null : relative } : null };
    }
    internal void FocusIssue(string path)
    {
        var field = path == "EvidenceBeforeMilliseconds" ? BeforeBox : path == "EvidenceAfterMilliseconds" ? AfterBox : RelativeDbcBox;
        field.BringIntoView(); field.Focus();
    }
    private void Invalid(TextBox box) { error.Text = ProtocolTestUi.Text("Test.InvalidNumber"); box.BringIntoView(); box.Focus(); }
}
