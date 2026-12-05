using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionRunConfigurationWindow : Window
{
    private readonly OnlineCanWorkspaceService workspace;
    private readonly TestCaseDefinition definition;
    private readonly Guid sessionId;
    private readonly string dbcPath, dbcHash;
    private readonly CanDatabase database;
    private readonly Guid[]? selection;
    private readonly bool waitAfterPreparation;
    private readonly Button start;
    private readonly Button preview;
    private readonly TabControl tabs = new();
    private readonly StackPanel fields = new();
    private readonly TextBlock errors = new() { Name = "InjectionRunError", Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? validation;
    private bool closed;
    internal ComboBox ChannelBox { get; } = new() { MinHeight = 30 };
    internal TextBox OutputBox { get; } = ProtocolTestUi.Box();
    internal BmsInjectionRunRequest? Request { get; private set; }
    internal BmsInjectionRunOverridesControl OverridesControl { get; }
    internal DataGrid PreviewTable { get; }
    internal IReadOnlyList<BmsInjectionEncodingPreview> PreviewRows { get; private set; } = [];

    internal BmsInjectionRunConfigurationWindow(ProtocolTestWorkspaceModel model, IReadOnlyCollection<Guid>? selected = null, bool waitAfterPreparation = false)
    {
        this.waitAfterPreparation = waitAfterPreparation;
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(errors.Name, errors);
        workspace = model.OnlineWorkspace ?? throw new InvalidOperationException("ONLINE_SOURCE_UNAVAILABLE");
        definition = TestCaseSnapshot.Detach(model.Document.Definition); database = model.Database!;
        dbcPath = model.DbcPath!; dbcHash = model.DbcHash!; selection = selected?.ToArray();
        sessionId = workspace.ActiveSession?.SessionId ?? Guid.Empty;
        Width = 820; Height = 620; MinWidth = 620; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Injection.Run.Configuration");
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        var root = new DockPanel { Margin = new(16) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true;
        start = ProtocolTestUi.Button(waitAfterPreparation ? "Injection.Run.Prepare" : selection is null ? "Injection.Run.Suite" : "Injection.Run.Selected", ButtonIcon.Play); start.Name = "StartInjectionRunButton";
        start.Click += async (_, _) => { try { if (await ValidateAsync() && !closed) DialogResult = true; }
            catch (Exception error) { if (!closed) errors.Text = ProtocolTestUi.Format("Test.CommandFailed", error.Message); } };
        preview = ProtocolTestUi.Button("Injection.Preview.Refresh", ButtonIcon.Details);
        preview.Click += async (_, _) =>
        {
            try { if (await PreviewAsync()) tabs.SelectedIndex = 1; }
            catch (Exception error) { if (!closed) errors.Text = ProtocolTestUi.Format("Test.CommandFailed", error.Message); }
        };
        commands.Children.Add(preview); commands.Children.Add(cancel); commands.Children.Add(start); DockPanel.SetDock(commands, Dock.Bottom); root.Children.Add(commands);
        DockPanel.SetDock(errors, Dock.Bottom); root.Children.Add(errors);
        fields.Children.Add(ProtocolTestUi.Row("Test.Online.Device", new TextBlock { Text = workspace.ActiveSession?.Device.DisplayName ?? "--", TextWrapping = TextWrapping.Wrap }));
        ChannelBox.ItemsSource = workspace.ActiveSession?.GetSnapshot().Channels.Where(c => c.State == CanChannelState.Running &&
            c.Configuration is { Mode: CanChannelMode.Normal, Protocol: CanProtocolType.ClassicCan }).Select(c => new ChannelChoice(c.ChannelIndex)).ToArray() ?? [];
        ChannelBox.SelectedIndex = ChannelBox.Items.Count > 0 ? 0 : -1;
        fields.Children.Add(ProtocolTestUi.Row("Injection.Run.Channel", ChannelBox));
        OutputBox.Text = BmsInjectionResultLibrary.DefaultRoot;
        OutputBox.IsReadOnly = true;
        OutputBox.ToolTip = OutputBox.Text;
        fields.Children.Add(ProtocolTestUi.Row("Test.OutputFolder", OutputBox));
        DockPanel.SetDock(fields, Dock.Top); root.Children.Add(fields);
        OverridesControl = new(definition, model.Signals) { Name = "InjectionOverridePanel" };
        RegisterName(OverridesControl.Name, OverridesControl);
        PreviewTable = new() { Name = "InjectionPreviewTable", AutoGenerateColumns = false, CanUserAddRows = false,
            IsReadOnly = true, EnableRowVirtualization = true, EnableColumnVirtualization = true, HeadersVisibility = DataGridHeadersVisibility.Column,
            RowHeight = 32, MinHeight = 100, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal };
        RegisterName(PreviewTable.Name, PreviewTable);
        foreach (var (key, property, width) in new[]
        {
            ("Injection.Preview.Frame", nameof(BmsInjectionEncodingPreview.FrameId), 130),
            ("Injection.Preview.Payload", nameof(BmsInjectionEncodingPreview.Payload), 230),
            ("Injection.Preview.Test", nameof(BmsInjectionEncodingPreview.Test), 150),
            ("Injection.Preview.Stage", nameof(BmsInjectionEncodingPreview.Stage), 100),
            ("Injection.Run.Step", nameof(BmsInjectionEncodingPreview.Step), 55),
            ("Injection.Design.Parameter", nameof(BmsInjectionEncodingPreview.Parameter), 230),
            ("Injection.Design.Operation", nameof(BmsInjectionEncodingPreview.Operation), 100),
            ("Injection.Preview.Value", nameof(BmsInjectionEncodingPreview.Value), 130),
            ("Injection.Preview.RawValue", nameof(BmsInjectionEncodingPreview.RawValue), 180)
        }) PreviewTable.Columns.Add(new DataGridTextColumn { Header = ProtocolTestUi.Text(key), Binding = new Binding(property), Width = width });
        var previewBody = new DockPanel { Margin = new(10) };
        var note = ProtocolTestUi.Label("Injection.Preview.Note"); note.Margin = new(0, 0, 0, 10);
        DockPanel.SetDock(note, Dock.Top); previewBody.Children.Add(note); previewBody.Children.Add(PreviewTable);
        var overridesTab = new TabItem { Content = new ScrollViewer { Content = OverridesControl, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        overridesTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Test.RunOverrides");
        var previewTab = new TabItem { Content = previewBody }; previewTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Injection.Preview.Title");
        tabs.Items.Add(overridesTab); tabs.Items.Add(previewTab); root.Children.Add(tabs); Content = root;
        OverridesControl.Edited += (_, _) => InvalidatePreview();
        OutputBox.TextChanged += (_, _) => InvalidatePreview();
        ChannelBox.SelectionChanged += (_, _) => { InvalidatePreview(); RefreshSourceGate(); };
        workspace.StateChanged += Workspace_StateChanged;
        RefreshSourceGate();
        Closed += (_, _) =>
        {
            closed = true;
            workspace.StateChanged -= Workspace_StateChanged;
            validation?.Cancel();
            if (DialogResult != true) Request = null;
        };
    }

    internal Task<bool> ValidateAsync() => EvaluateAsync(true);
    internal Task<bool> PreviewAsync() => EvaluateAsync(false);

    private async Task<bool> EvaluateAsync(bool forRun)
    {
        if (closed || validation is not null) return false;
        InvalidatePreview();
        var channel = ChannelBox.SelectedItem as ChannelChoice;
        if (forRun && SourceIssue(channel?.Index) is { } sourceIssue)
        {
            errors.Text = ProtocolIssueText.Description(sourceIssue);
            RefreshSourceGate();
            return false;
        }
        if (!OverridesControl.TryRead(out var injection, out var business, out var inputIssues))
        { ShowIssues(inputIssues); return false; }
        using var token = new CancellationTokenSource(); validation = token;
        fields.IsEnabled = tabs.IsEnabled = start.IsEnabled = preview.IsEnabled = false;
        try
        {
            var output = OutputBox.Text;
            await Task.Yield();
            var result = await Task.Run(() => BmsInjectionSuitePreflight.Prepare(definition, database, dbcHash,
                injection, business, selection), token.Token);
            if (closed || token.IsCancellationRequested) return false;
            if (!result.Succeeded) { ShowIssues(result.Issues); return false; }
            PreviewRows = BmsInjectionEncodingPreview.FromPlan(result.Plan!); PreviewTable.ItemsSource = PreviewRows;
            if (!forRun) { errors.Text = ""; return true; }
            if (SourceIssue(channel!.Index) is { } refreshedSourceIssue)
            { errors.Text = ProtocolIssueText.Description(refreshedSourceIssue); return false; }
            string directory;
            try { directory = BmsInjectionResultLibrary.NewRunDirectory(output); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            { errors.Text = ProtocolIssueText.Description("OUTPUT_DIRECTORY_INVALID"); return false; }
            Request = new(definition, dbcPath, directory, sessionId, channel.Index)
            { SelectedTestIds = selection, ManualStart = waitAfterPreparation ? new BmsInjectionManualStart() : null,
                InjectionOverrides = injection, ParameterOverrides = business };
            errors.Text = ""; return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            validation = null;
            if (!closed)
            {
                fields.IsEnabled = tabs.IsEnabled = preview.IsEnabled = true;
                RefreshSourceGate();
            }
        }
    }

    private void Workspace_StateChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(RefreshSourceGate);
            return;
        }
        RefreshSourceGate();
    }

    private void RefreshSourceGate()
    {
        if (closed || validation is not null)
        {
            start.IsEnabled = false;
            return;
        }
        var issue = SourceIssue((ChannelBox.SelectedItem as ChannelChoice)?.Index);
        start.IsEnabled = issue is null;
        if (issue is not null)
            errors.Text = ProtocolIssueText.Description(issue);
    }

    private string? SourceIssue(int? index)
    {
        if (index is null || workspace.ActiveSession is not { } session || session.SessionId != sessionId)
            return "ONLINE_SOURCE_UNAVAILABLE";
        var snapshot = session.GetSnapshot();
        if (snapshot.DeviceState != CanDeviceSessionState.Open || snapshot.Channels.All(c => c.ChannelIndex != index.Value ||
            c.State != CanChannelState.Running || c.Configuration is not { Mode: CanChannelMode.Normal, Protocol: CanProtocolType.ClassicCan }))
            return "ONLINE_SOURCE_UNAVAILABLE";
        return snapshot.Integrity == CanSessionIntegrity.Complete ? null : "ONLINE_SOURCE_INCOMPLETE";
    }

    private void InvalidatePreview() { Request = null; PreviewRows = []; PreviewTable.ItemsSource = null; }
    private void ShowIssues(IReadOnlyList<TestCaseIssue> issues)
    {
        errors.Text = string.Join("\n", issues.Take(6).Select(ProtocolIssueText.Format));
        tabs.SelectedIndex = 0;
        if (issues.Count > 0) OverridesControl.FocusIssue(issues[0]);
    }
    private sealed record ChannelChoice(int Index) { public override string ToString() => $"CAN{Index + 1}"; }
}
