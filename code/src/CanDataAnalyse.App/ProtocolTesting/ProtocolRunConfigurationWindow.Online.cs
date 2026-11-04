using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record OnlineProtocolConfigurationContext(OnlineCanWorkspaceService Workspace, string DbcPath);

internal sealed partial class ProtocolRunConfigurationWindow
{
    private readonly OnlineProtocolConfigurationContext? onlineContext;
    private Guid onlineSessionId;
    private readonly List<(Guid Id, CheckBox Control)> onlineRules = [];
    internal ComboBox OnlineChannelBox { get; } = new() { MinHeight = 30 };
    internal CheckBox SelectedRulesBox { get; } = new();
    internal TextBox NoFramesBox { get; } = ProtocolTestUi.Box("5", true);
    internal CheckBox DurationBox { get; } = new();
    internal TextBox DurationSecondsBox { get; } = ProtocolTestUi.Box("60", true);
    internal TextBox EvidenceBeforeBox { get; } = ProtocolTestUi.Box("5", true);
    internal TextBox EvidenceAfterBox { get; } = ProtocolTestUi.Box("5", true);
    public OnlineProtocolTestRequest? OnlineRequest { get; private set; }

    private void BuildOnlineControls(Panel body)
    {
        var session = onlineContext!.Workspace.ActiveSession;
        onlineSessionId = session?.SessionId ?? Guid.Empty;
        body.Children.Add(ProtocolTestUi.Row("Test.Online.Device", new TextBlock
        { Text = session?.Device.DisplayName ?? ProtocolTestUi.Text("Test.Online.NoSource"), TextWrapping = TextWrapping.Wrap }));
        OnlineChannelBox.ItemsSource = session?.GetSnapshot().Channels.Where(channel => channel.State == CanChannelState.Running)
            .Select(channel => new OnlineChannelChoice(channel.ChannelIndex)).ToArray() ?? [];
        OnlineChannelBox.SelectedIndex = OnlineChannelBox.Items.Count > 0 ? 0 : -1;
        body.Children.Add(ProtocolTestUi.Row("Test.Online.Channel", OnlineChannelBox));
        body.Children.Add(ProtocolTestUi.Row("Test.Online.NoFrames", NoFramesBox));
        DurationBox.SetResourceReference(ContentControl.ContentProperty, "Test.Online.LimitDuration");
        DurationSecondsBox.IsEnabled = false;
        DurationBox.Checked += (_, _) => DurationSecondsBox.IsEnabled = true;
        DurationBox.Unchecked += (_, _) => DurationSecondsBox.IsEnabled = false;
        var duration = new Grid { Margin = new(0, 0, 0, 10) };
        duration.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        duration.ColumnDefinitions.Add(new() { Width = new(180) });
        DurationBox.VerticalAlignment = VerticalAlignment.Center; duration.Children.Add(DurationBox);
        Grid.SetColumn(DurationSecondsBox, 1); duration.Children.Add(DurationSecondsBox); body.Children.Add(duration);
        body.Children.Add(ProtocolTestUi.Row("Test.Online.EvidenceBefore", EvidenceBeforeBox));
        body.Children.Add(ProtocolTestUi.Row("Test.Online.EvidenceAfter", EvidenceAfterBox));
        SelectedRulesBox.SetResourceReference(ContentControl.ContentProperty, "Test.Online.SelectedRules");
        SelectedRulesBox.Margin = new(0, 4, 0, 8); body.Children.Add(SelectedRulesBox);
        var choices = new StackPanel();
        foreach (var rule in definition.Rules.Where(rule => rule.Enabled))
        {
            var check = new CheckBox { Content = new TextBlock { Text = rule.Name, TextWrapping = TextWrapping.Wrap },
                IsChecked = true, Margin = new(0, 4, 0, 4) };
            choices.Children.Add(check); onlineRules.Add((rule.Id, check));
        }
        var list = new ScrollViewer { Content = choices, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed, Margin = new(12, 0, 0, 12) };
        SelectedRulesBox.Checked += (_, _) => list.Visibility = Visibility.Visible;
        SelectedRulesBox.Unchecked += (_, _) => list.Visibility = Visibility.Collapsed;
        body.Children.Add(list);
    }

    internal void SelectOnlineRules(IReadOnlyCollection<Guid> ids)
    {
        SelectedRulesBox.IsChecked = true;
        foreach (var choice in onlineRules) choice.Control.IsChecked = ids.Contains(choice.Id);
    }

    private bool CaptureOnlineRequest(out OnlineProtocolTestRequest? request)
    {
        request = null;
        if (onlineContext is null) return true;
        var session = onlineContext.Workspace.ActiveSession;
        if (session is null || session.SessionId != onlineSessionId || session.GetSnapshot().DeviceState != CanDeviceSessionState.Open ||
            OnlineChannelBox.SelectedItem is not OnlineChannelChoice choice ||
            session.GetSnapshot().Channels.All(channel => channel.ChannelIndex != choice.Index || channel.State != CanChannelState.Running))
            return Invalid("ONLINE_SOURCE_UNAVAILABLE", "Online.Channel");
        if (!Seconds(NoFramesBox.Text, false, out var noFrames)) return Invalid("ONLINE_DURATION_INVALID", "Online.NoFrames");
        TimeSpan? maximum = null;
        if (DurationBox.IsChecked == true)
        {
            if (!Seconds(DurationSecondsBox.Text, false, out var limit)) return Invalid("ONLINE_DURATION_INVALID", "Online.Duration");
            maximum = limit;
        }
        if (!Seconds(EvidenceBeforeBox.Text, true, out var before)) return Invalid("ONLINE_DURATION_INVALID", "Online.EvidenceBefore");
        if (!Seconds(EvidenceAfterBox.Text, true, out var after)) return Invalid("ONLINE_DURATION_INVALID", "Online.EvidenceAfter");
        var selected = SelectedRulesBox.IsChecked == true ? onlineRules.Where(entry => entry.Control.IsChecked == true).Select(entry => entry.Id).ToArray() : null;
        if (selected is { Length: 0 }) return Invalid("ONLINE_RULE_SELECTION_REQUIRED", "Online.Rules");
        request = new(definition, onlineContext.DbcPath, "", session.SessionId, choice.Index)
        {
            NoFramesTimeout = noFrames, MaximumDuration = maximum, SelectedRuleIds = selected,
            EvidenceBeforeMilliseconds = (decimal)before.Ticks / TimeSpan.TicksPerMillisecond,
            EvidenceAfterMilliseconds = (decimal)after.Ticks / TimeSpan.TicksPerMillisecond
        };
        return true;
        bool Invalid(string code, string field) { ShowIssues([new(code, null, field)]); return false; }
    }

    private static bool Seconds(string text, bool allowZero, out TimeSpan value)
    {
        value = default;
        if (!ProtocolTestUi.Number(text, out var seconds) || seconds < 0 || (!allowZero && seconds == 0)) return false;
        try { value = TimeSpan.FromSeconds(seconds); return allowZero || value > TimeSpan.Zero; }
        catch (OverflowException) { return false; }
    }

    private FrameworkElement? OnlineIssueTarget(string field) => field switch
    {
        "Online.Channel" => OnlineChannelBox, "Online.NoFrames" => NoFramesBox, "Online.Duration" => DurationSecondsBox,
        "Online.EvidenceBefore" => EvidenceBeforeBox, "Online.EvidenceAfter" => EvidenceAfterBox, "Online.Rules" => SelectedRulesBox, _ => null
    };

    private sealed record OnlineChannelChoice(int Index) { public override string ToString() => $"CAN{Index + 1}"; }
}
