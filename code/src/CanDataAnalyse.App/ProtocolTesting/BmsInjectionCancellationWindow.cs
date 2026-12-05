using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionCancellationWindow : Window
{
    private readonly ProtocolTestWorkspaceModel model;
    private readonly Guid sessionId;
    private readonly Button inject;
    private readonly Button cancel;
    private readonly Button clearAll;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 10) };
    private readonly TextBox evidence = ProtocolTestUi.Box();
    private readonly DispatcherTimer timer;
    private Task? operation;
    private bool busy, closing, closed, approvedClose;
    internal ComboBox ChannelBox { get; } = new() { MinHeight = 30 };
    internal BmsInjectionParameterSelector ParameterBox { get; } = new(ordinaryOnly: true) { MinHeight = 30 };
    internal TextBox ValueBox { get; } = ProtocolTestUi.Box();
    internal string ValueUnitText => valueUnit.Text;
    private readonly TextBlock valueUnit = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    internal string StatusText => status.Text;
    internal BmsInjectionExecutionResult? LastExecution { get; private set; }

    internal BmsInjectionCancellationWindow(ProtocolTestWorkspaceModel model)
    {
        this.model = model; sessionId = model.OnlineWorkspace?.ActiveSession?.SessionId ?? Guid.Empty;
        Width = 680; Height = 470; MinWidth = 520; MinHeight = 400; FontSize = TextPresentation.BodySize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Injection.Cancel.Title");
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        var root = new DockPanel { Margin = new(16) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var close = ProtocolTestUi.Button("Common.Close", ButtonIcon.Cancel); close.Click += (_, _) => Close();
        inject = ProtocolTestUi.Button("Injection.Manual.SetSelected", ButtonIcon.Play); inject.Name = "SetSelectedInjectionButton";
        inject.Click += async (_, _) => { if (!busy) { operation = InjectAsync(); await operation; } };
        cancel = ProtocolTestUi.Button("Injection.Cancel.Selected", ButtonIcon.Disconnect); cancel.Name = "CancelSelectedInjectionButton";
        cancel.Click += async (_, _) => { if (!busy) { operation = ExecuteAsync(); await operation; } };
        clearAll = ProtocolTestUi.Button("Injection.Cancel.ClearAll", ButtonIcon.Delete); clearAll.Name = "ClearAllInjectionsButton";
        clearAll.Click += async (_, _) =>
        {
            if (busy || MessageBox.Show(this, ProtocolTestUi.Text("Injection.Cancel.ClearAllWarning"),
                ProtocolTestUi.Text("Injection.Cancel.ClearAll"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            operation = ExecuteAsync(true); await operation;
        };
        commands.Children.Add(inject); commands.Children.Add(cancel); commands.Children.Add(clearAll); commands.Children.Add(close);
        DockPanel.SetDock(commands, Dock.Bottom); root.Children.Add(commands);
        var fields = new StackPanel(); DockPanel.SetDock(fields, Dock.Top); root.Children.Add(fields);
        fields.Children.Add(ProtocolTestUi.Row("Test.Online.Device", new TextBlock
        { Text = model.OnlineWorkspace?.ActiveSession?.Device.DisplayName ?? "--", TextWrapping = TextWrapping.Wrap }));
        ChannelBox.ItemsSource = model.OnlineWorkspace?.ActiveSession?.GetSnapshot().Channels.Where(c =>
            c.State == CanChannelState.Running && c.Configuration is { Protocol: CanProtocolType.ClassicCan, Mode: CanChannelMode.Normal })
            .Select(c => new ChannelChoice(c.ChannelIndex)).ToArray() ?? [];
        ChannelBox.SelectedIndex = ChannelBox.Items.Count > 0 ? 0 : -1;
        ParameterBox.SelectedIndex = 0;
        fields.Children.Add(ProtocolTestUi.Row("Injection.Run.Channel", ChannelBox));
        fields.Children.Add(ProtocolTestUi.Row("Injection.Design.Parameter", ParameterBox));
        var value = new DockPanel();
        DockPanel.SetDock(valueUnit, Dock.Right); value.Children.Add(valueUnit); value.Children.Add(ValueBox);
        fields.Children.Add(ProtocolTestUi.Row("Injection.Manual.Value", value));
        fields.Children.Add(new TextBlock { Text = ProtocolTestUi.Text("Injection.Cancel.ClearAllHelp"), TextWrapping = TextWrapping.Wrap,
            Foreground = TextPresentation.MutedBrush, Margin = new(0, 8, 0, 0) });
        fields.Children.Add(status);
        evidence.IsReadOnly = true; evidence.TextWrapping = TextWrapping.Wrap; evidence.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        evidence.VerticalContentAlignment = VerticalAlignment.Top; evidence.FontFamily = new FontFamily("Consolas");
        root.Children.Add(evidence); Content = root;
        ChannelBox.SelectionChanged += (_, _) => ClearResult();
        ParameterBox.SelectionChanged += (_, _) => { RefreshValueEditor(); ClearResult(); };
        ValueBox.TextChanged += (_, _) => { if (!busy) UpdateAvailability(); };
        timer = new(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => UpdateAvailability(), Dispatcher); timer.Start();
        Closing += WindowClosing;
        Closed += (_, _) => { closed = true; timer.Stop(); };
        status.Text = ProtocolTestUi.Text("Injection.Manual.NotRequested"); RefreshValueEditor(); UpdateAvailability();
    }

    internal Task InjectSelectedAsync()
    {
        if (busy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
        operation = InjectAsync(); return operation;
    }

    internal Task CancelSelectedAsync()
    {
        if (busy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
        operation = ExecuteAsync(); return operation;
    }

    internal Task ClearAllAsync()
    {
        if (busy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
        operation = ExecuteAsync(true); return operation;
    }

    private async Task ExecuteAsync(bool all = false)
    {
        if (closed || closing || busy) return;
        if (!SourceAvailable() || ChannelBox.SelectedItem is not ChannelChoice channel || !all && ParameterBox.SelectedItem is null)
        { status.Text = ProtocolIssueText.Description("ONLINE_SOURCE_UNAVAILABLE"); status.Foreground = Brushes.Firebrick; return; }
        var parameterId = all ? BmsInjectionRequest.ClearAllCommandId : ParameterBox.SelectedItem!.Id;
        busy = true; LastExecution = null; evidence.Text = "";
        status.Text = ProtocolTestUi.Text(all ? "Injection.Cancel.ClearAllWaiting" : "Injection.Cancel.Waiting"); status.Foreground = TextPresentation.HeadingBrush; UpdateAvailability();
        try
        {
            var result = await model.CancelInjectionAsync(sessionId, channel.Index, parameterId);
            LastExecution = result;
            if (!closed)
            {
                var statusKey = all ? result.InjectionConfirmed ? "Injection.Cancel.ClearAllConfirmed" : "Injection.Cancel.ClearAllUnconfirmed" :
                    result.InjectionConfirmed ? "Injection.Cancel.Confirmed" : "Injection.Cancel.Unconfirmed";
                status.Text = ProtocolTestUi.Text(statusKey) + "\n" +
                    (result.InjectionConfirmed && result.SendResult is { Succeeded: false } ? ProtocolTestUi.Format("Injection.Cancel.SendAbnormal",
                        result.SendResult.Error?.Code.ToString() ?? result.Outcome.ToString()) : result.Outcome == BmsInjectionOutcome.Canceled
                        ? ProtocolTestUi.Text("Injection.Run.Stopped") : result.Outcome.ToString());
                status.Foreground = result.Succeeded ? Brushes.ForestGreen : Brushes.Firebrick;
                evidence.Text = ProtocolTestUi.Text("Injection.Run.Request") + ": " + Hex(result.Request?.Frame.Data) + "\n" +
                    ProtocolTestUi.Text("Injection.Run.Reply") + ": " + Hex(result.Reply?.Evidence.Frame.Data) +
                    "\n" + ProtocolTestUi.Text("Injection.Run.SdkResult") + ": " + (result.SendResult is { } sent
                        ? sent.Succeeded ? ProtocolTestUi.Text("Injection.Run.SdkSucceeded") : sent.Error?.Code.ToString() ?? "--" : "--") +
                    (result.Error is { } error ? "\n" + error.Code : "");
            }
        }
        catch (Exception error)
        { if (!closed) { status.Text = ProtocolTestUi.Format("Test.CommandFailed", error.Message); status.Foreground = Brushes.Firebrick; } }
        finally { busy = false; if (!closed) UpdateAvailability(); }
    }

    private async Task InjectAsync()
    {
        if (closed || closing || busy) return;
        if (!SourceAvailable() || ChannelBox.SelectedItem is not ChannelChoice channel ||
            ParameterBox.SelectedItem is not { } choice || !TryReadValue(choice.Id, ValueBox.Text, out var value))
        {
            status.Text = ProtocolTestUi.Text("Injection.Manual.InvalidValue");
            status.Foreground = Brushes.Firebrick;
            return;
        }
        busy = true; LastExecution = null; evidence.Text = "";
        status.Text = ProtocolTestUi.Text("Injection.Manual.Waiting"); status.Foreground = TextPresentation.HeadingBrush; UpdateAvailability();
        try
        {
            var result = await model.SetInjectionAsync(sessionId, channel.Index, choice.Id, value);
            LastExecution = result;
            if (!closed)
            {
                status.Text = ProtocolTestUi.Text(result.InjectionConfirmed ? "Injection.Manual.Confirmed" : "Injection.Manual.Unconfirmed") +
                    "\n" + (result.InjectionConfirmed && result.SendResult is { Succeeded: false }
                        ? ProtocolTestUi.Format("Injection.Cancel.SendAbnormal", result.SendResult.Error?.Code.ToString() ?? result.Outcome.ToString())
                        : result.Outcome.ToString());
                status.Foreground = result.Succeeded ? Brushes.ForestGreen : Brushes.Firebrick;
                evidence.Text = ProtocolTestUi.Text("Injection.Run.Request") + ": " + Hex(result.Request?.Frame.Data) + "\n" +
                    ProtocolTestUi.Text("Injection.Run.Reply") + ": " + Hex(result.Reply?.Evidence.Frame.Data) + "\n" +
                    ProtocolTestUi.Text("Injection.Run.SdkResult") + ": " + (result.SendResult is { } sent
                        ? sent.Succeeded ? ProtocolTestUi.Text("Injection.Run.SdkSucceeded") : sent.Error?.Code.ToString() ?? "--" : "--") +
                    (result.Error is { } error ? "\n" + error.Code : "");
            }
        }
        catch (Exception error)
        { if (!closed) { status.Text = ProtocolTestUi.Format("Test.CommandFailed", error.Message); status.Foreground = Brushes.Firebrick; } }
        finally { busy = false; if (!closed) UpdateAvailability(); }
    }

    private bool SourceAvailable() => sessionId != Guid.Empty && model.OnlineWorkspace?.ActiveSession is { } session &&
        session.SessionId == sessionId && session.GetSnapshot() is { DeviceState: CanDeviceSessionState.Open, Integrity: CanSessionIntegrity.Complete } snapshot &&
        ChannelBox.SelectedItem is ChannelChoice channel && snapshot.Channels.Any(c => c.ChannelIndex == channel.Index &&
            c.State == CanChannelState.Running && c.Configuration is { Protocol: CanProtocolType.ClassicCan, Mode: CanChannelMode.Normal });

    private void ClearResult()
    { if (!busy) { LastExecution = null; evidence.Text = ""; status.Text = ProtocolTestUi.Text("Injection.Manual.NotRequested"); status.Foreground = TextPresentation.BodyBrush; UpdateAvailability(); } }

    private void UpdateAvailability()
    {
        ChannelBox.IsEnabled = ParameterBox.IsEnabled = ValueBox.IsEnabled = !busy && !closing;
        cancel.IsEnabled = !busy && !closing && !model.IsBusy && SourceAvailable();
        inject.IsEnabled = cancel.IsEnabled && ParameterBox.SelectedItem is { } choice && TryReadValue(choice.Id, ValueBox.Text, out _);
        clearAll.IsEnabled = cancel.IsEnabled;
    }

    private void RefreshValueEditor()
    {
        if (ParameterBox.SelectedItem is not { } choice) { valueUnit.Text = ""; return; }
        valueUnit.Text = ManualUnit(choice.Id);
        ValueBox.ToolTip = choice.Parameter?.Kind == BmsInjectionValueKind.RawBytes
            ? "填写 0 或 1" : choice.Resolution;
    }

    private static bool TryReadValue(ushort id, string text, out decimal value)
    {
        value = 0;
        if (!BmsInjectionDesignUi.Decimal(text, out var entered)) return false;
        var parameter = BmsInjectionParameters.Get(id);
        if (parameter.Kind == BmsInjectionValueKind.RawBytes)
        {
            if (entered is not (0 or 1)) return false;
            value = entered; return true;
        }
        if (BmsInjectionDesignUi.IsCellVoltage(id)) entered /= 1000m;
        try { parameter.Encode(entered); value = entered; return true; }
        catch (ArgumentException) { return false; }
    }

    private static string ManualUnit(ushort id) => BmsInjectionDesignUi.IsCellVoltage(id) ? "mV" : BmsInjectionParameters.Get(id).Unit switch
        { "degC" => "℃", "count" => "次", var unit => unit };

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (approvedClose || !busy) return;
        e.Cancel = true;
        if (closing) return;
        closing = true; model.Cancel(); UpdateAvailability();
        status.Text = ProtocolTestUi.Text("Injection.Cancel.Stopping");
        await Dispatcher.Yield(DispatcherPriority.Normal);
        if (operation is { } pending) await pending;
        approvedClose = true; if (!closed) Close();
    }

    private static string Hex(IEnumerable<byte>? bytes) => bytes is null ? "--" : string.Join(" ", bytes.Select(b => b.ToString("X2")));
    private sealed record ChannelChoice(int Index) { public override string ToString() => $"CAN{Index + 1}"; }
}
