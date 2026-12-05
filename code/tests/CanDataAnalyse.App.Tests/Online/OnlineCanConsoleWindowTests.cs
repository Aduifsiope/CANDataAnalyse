using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineCanConsoleWindowTests
{
    [Test]
    public async Task CanFdDeviceShowsProtocolDataBitrateAndTerminationSettings()
    {
        if (Application.Current is null)
        {
            var app = new CanDataAnalyse.App.App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd,
            new HashSet<CanChannelMode> { CanChannelMode.Normal, CanChannelMode.ListenOnly },
            CanBitrateCapabilities.Fixed([500_000], [2_000_000, 4_000_000]),
            CreateTimestampCapability(),
            supportsTermination: true);
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(new VirtualDeviceScenario("can-fd-settings", capabilities))]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(workspace);
        typeof(OnlineCanWorkspaceControl).GetMethod("RefreshState",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.WorkspaceControl, null);
        var settings = window.CreateConsoleSettings();
        try
        {
            var panel = settings.FirstChannel;
            var protocol = (ComboBox)panel.FindName("ProtocolBox");
            var dataBitrate = (ComboBox)panel.FindName("DataBitrateBox");
            var termination = (CheckBox)panel.FindName("TerminationCheckBox");
            Assert.Multiple(() =>
            {
                Assert.That(protocol.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(protocol.Items.Count, Is.EqualTo(2));
                Assert.That(dataBitrate.Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(termination.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(termination.IsChecked, Is.True);
            });

            protocol.SelectedValue = CanProtocolType.CanFd;
            var configuration = panel.CreateConfiguration(0, CanAcceptanceFilter.AcceptAll);
            Assert.Multiple(() =>
            {
                Assert.That(dataBitrate.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(configuration.Protocol, Is.EqualTo(CanProtocolType.CanFd));
                Assert.That(configuration.DataBitrate, Is.EqualTo(2_000_000));
                Assert.That(configuration.TerminationEnabled, Is.True);
            });
        }
        finally
        {
            settings.Close();
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [Test]
    public async Task SupportedDevicesCommandIsAvailableWithoutAConnection()
    {
        if (Application.Current is null)
        {
            var app = new CanDataAnalyse.App.App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        try
        {
            var button = (Button)window.FindName("SupportedDevicesButton");
            Assert.Multiple(() =>
            {
                Assert.That(button, Is.Not.Null);
                Assert.That(button.IsEnabled, Is.True);
                Assert.That(CanDataAnalyse.App.Controls.ButtonIcon.GetGlyph(button),
                    Is.EqualTo(CanDataAnalyse.App.Controls.ButtonIcon.Details));
            });
        }
        finally { window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task SendPanelUsesSchemeAWithSingleListAndRunTabs()
    {
        if (Application.Current is null)
        {
            var app = new CanDataAnalyse.App.App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(((TabControl)window.FindName("SendModeTabs")).Items.Count, Is.EqualTo(3));
                Assert.That(((ColumnDefinition)window.FindName("SendPanelColumn")).Width.Value, Is.EqualTo(400));
                Assert.That(((GridSplitter)window.FindName("SendPanelSplitter")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(((TextBox)window.FindName("PeriodMillisecondsTextBox")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(((Button)window.FindName("StartPeriodicButton")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(((Button)window.FindName("StopSelectedPeriodicButton")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(window.FindName("PeriodicStatusText"), Is.TypeOf<TextBlock>());
                Assert.That(((ComboBox)window.FindName("PeriodicEndModeBox")).Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(((TextBox)window.FindName("PeriodicEndValueTextBox")).Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(((TextBox)window.FindName("PeriodicDelayTextBox")).Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(((DataGrid)window.FindName("TransmitListGrid")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(((DataGrid)window.FindName("TransmitListGrid")).IsReadOnly, Is.False);
                Assert.That(((DataGrid)window.FindName("TransmitRunsGrid")).Visibility, Is.EqualTo(Visibility.Visible));
            });

            ((Button)window.FindName("AddTransmitListRowButton"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var list = (DataGrid)window.FindName("TransmitListGrid");
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Multiple(() =>
            {
                Assert.That(list.Items.Count, Is.EqualTo(1));
                Assert.That(list.CurrentCell.Column?.Header?.ToString(), Is.EqualTo("名称"));
                Assert.That(list.Columns.Take(list.Columns.Count - 1).All(column => !column.IsReadOnly), Is.True);
                Assert.That(list.Columns[^1].IsReadOnly, Is.True);
            });
        }
        finally { window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task TransmitListSendsEveryEnabledRow()
    {
        if (Application.Current is null)
        {
            var app = new CanDataAnalyse.App.App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed([500_000]),
            CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("transmit-list", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(scenario)],
            options: new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(new CanChannelConfiguration(
            0,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal))).Succeeded, Is.True);
        Assert.That(workspace.UnlockChannel(0).Succeeded, Is.True);

        var window = new OnlineCanConsoleWindow(workspace);
        try
        {
            typeof(OnlineCanWorkspaceControl).GetMethod("RefreshState",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.WorkspaceControl, null);
            var add = (Button)window.FindName("AddTransmitListRowButton");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var send = (Button)window.FindName("SendTransmitListOnceButton");
            Assert.That(send.IsEnabled, Is.True);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (scenario.SendCallCount < 2)
            {
                await Task.Delay(10, timeout.Token);
            }

            Assert.Multiple(() =>
            {
                Assert.That(scenario.SendCallCount, Is.EqualTo(2));
                Assert.That(((TextBlock)window.FindName("TransmitListStatusText")).Text,
                    Does.Contain("成功发送 2 项"));
            });
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [Test]
    public async Task SendPanelToggleChangesItsVectorIconAndTooltip()
    {
        if (Application.Current is null)
        {
            var app = new CanDataAnalyse.App.App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CanDataAnalyse.App;component/Resources/Localization/Strings.zh-CN.xaml", UriKind.Relative)
        });
        try
        {
            var button = (Button)window.FindName("SendPanelRailButton");
            var column = (ColumnDefinition)window.FindName("SendPanelColumn");
            Assert.That(CanDataAnalyse.App.Controls.ButtonIcon.GetGlyph(button), Is.EqualTo(CanDataAnalyse.App.Controls.ButtonIcon.ChevronRight));
            Assert.That(button.ToolTip, Is.Not.Null);
            Assert.That(System.Windows.Automation.AutomationProperties.GetName(button), Is.EqualTo(button.ToolTip?.ToString()));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(column.Width.Value, Is.Zero);
            Assert.That(CanDataAnalyse.App.Controls.ButtonIcon.GetGlyph(button), Is.EqualTo(CanDataAnalyse.App.Controls.ButtonIcon.ChevronLeft));
            Assert.That(button.ToolTip, Is.Not.Null);
            Assert.That(System.Windows.Automation.AutomationProperties.GetName(button), Is.EqualTo(button.ToolTip?.ToString()));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(column.Width.Value, Is.GreaterThan(0));
            Assert.That(CanDataAnalyse.App.Controls.ButtonIcon.GetGlyph(button), Is.EqualTo(CanDataAnalyse.App.Controls.ButtonIcon.ChevronRight));
        }
        finally { window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task IntegrityAcknowledgementPersistsAndNewIncidentsRearmWithoutRestoringCompleteness()
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }), CreateTimestampCapability());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(new VirtualDeviceScenario("acknowledgement", capabilities))]);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        var session = workspace.ActiveSession!;
        var diagnostic = new CanSessionDiagnostic(CanSessionDiagnosticCode.RecordingFailed,
            "Recording write failed.", DateTimeOffset.Now, Guid.NewGuid());
        session.ReportRecordingFailure(diagnostic);
        var window = new OnlineCanConsoleWindow(workspace);
        void Refresh() => typeof(OnlineCanWorkspaceControl).GetMethod("RefreshState",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.WorkspaceControl, null);
        try
        {
            Refresh();
            var button = (Button)window.FindName("AcknowledgeIntegrityAlertButton");
            Assert.That(button.Visibility, Is.EqualTo(Visibility.Visible));
            var oldRevision = workspace.IntegrityAlert.Revision;
            session.ReportRecordingFailure(diagnostic);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(workspace.IntegrityAlert.RequiresAcknowledgement, Is.True,
                "A stale button must not acknowledge an unseen incident.");
            Assert.That(workspace.AcknowledgeIntegrityAlert(oldRevision), Is.False);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Multiple(() =>
            {
                Assert.That(workspace.IntegrityAlert.AcknowledgedAt, Is.Not.Null);
                Assert.That(button.Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
            });
            window.AllowApplicationClose(); window.Close();
            window = new OnlineCanConsoleWindow(workspace);
            Refresh();
            Assert.That(((Button)window.FindName("AcknowledgeIntegrityAlertButton")).Visibility,
                Is.EqualTo(Visibility.Collapsed));
            for (var i = 0; i < 300; i++) session.ReportRecordingFailure(diagnostic);
            Refresh();
            Assert.That(workspace.IntegrityAlert.RequiresAcknowledgement, Is.True);
            Assert.That(session.GetSnapshot().IntegrityAlertVersion, Is.EqualTo(302));
            await workspace.DisconnectAsync();
            Refresh();
            Assert.That(workspace.IntegrityAlert.RequiresAcknowledgement, Is.True);
            Assert.That(workspace.AcknowledgeIntegrityAlert(workspace.IntegrityAlert.Revision), Is.True);
            Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
            workspace.ActiveSession!.ReportRecordingDiagnostic(new CanSessionDiagnostic(
                CanSessionDiagnosticCode.RecordingBacklog, "Queue backlog.", DateTimeOffset.Now));
            Assert.Multiple(() =>
            {
                Assert.That(workspace.IntegrityAlert.RequiresAcknowledgement, Is.True);
                Assert.That(workspace.ActiveSession.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            });
            workspace.ActiveSession.ReportRecordingDiagnostic(new CanSessionDiagnostic(
                CanSessionDiagnosticCode.RecordingBacklogRecovered, "Queue recovered.", DateTimeOffset.Now));
            Assert.That(workspace.IntegrityAlert.RequiresAcknowledgement, Is.True);
        }
        finally { window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task ConsoleProvidesIntegrityAcknowledgementCommand()
    {
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        try { Assert.That(window.FindName("AcknowledgeIntegrityAlertButton"), Is.TypeOf<Button>()); }
        finally { window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task ClosingConsoleRetainsWorkspacePumpAndDisplaySettings()
    {
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var pump = composition.Workspace.DisplayPump;
        var first = new OnlineCanConsoleWindow(composition.Workspace);
        first.AllowApplicationClose();
        pump.SetCapacity(10_000);
        pump.Model.SetHistoryDuration(TimeSpan.FromMinutes(1));
        first.Close();
        Assert.That(pump.Completion.IsCompleted, Is.False);
        var second = new OnlineCanConsoleWindow(composition.Workspace);
        try
        {
            Assert.That(composition.Workspace.DisplayPump, Is.SameAs(pump));
            var settings = second.CreateConsoleSettings();
            Assert.That(settings.Value, Is.EqualTo(10_000));
            settings.Close();
            Assert.That(pump.Model.HistoryDuration, Is.EqualTo(TimeSpan.FromMinutes(1)));
        }
        finally { second.AllowApplicationClose(); second.Close(); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RecordingControlsReflectActiveAndStoppedSession(bool testOwned)
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }), CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("recording-controls", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            $"recording-controls-{Guid.NewGuid():N}.asc");
        var volume = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,
            System.IO.Path.GetFileNameWithoutExtension(path) + ".part0001.asc");
        var window = new OnlineCanConsoleWindow(workspace);
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanWorkspaceControl)
            .GetField("_displayPump", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window.WorkspaceControl)!;
        var start = (Button)window.FindName("StartRecordingButton");
        var stop = (Button)window.FindName("StopRecordingButton");
        var settings = (Button)window.FindName("ConsoleSettingsButton");
        var openFolder = (Button)window.FindName("OpenRecordingFolderButton");
        OnlineRecordingLease? lease = null;
        try
        {
            Assert.That(start.IsEnabled, Is.True);
            Assert.That(stop.IsEnabled, Is.False);
            Assert.That(settings.IsEnabled, Is.True);
            Assert.That(openFolder.IsEnabled, Is.False);
            var options = new OnlineAscRecordingOptions(path, MinimumFreeBytes: 0, EnableTimeRotation: false);
            if (testOwned)
            {
                var acquired = await workspace.AcquireTestRecordingAsync(Guid.NewGuid(), options);
                Assert.That(acquired.Succeeded, Is.True);
                lease = acquired.Lease;
            }
            else Assert.That((await workspace.StartRecordingAsync(options)).Succeeded, Is.True);
            typeof(OnlineCanWorkspaceControl).GetMethod("RefreshState",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.WorkspaceControl, null);
            Assert.That(start.IsEnabled, Is.False);
            Assert.That(stop.IsEnabled, Is.EqualTo(!testOwned));
            var statusText = ((TextBlock)window.FindName("RecordingStatusText")).Text;
            Assert.That(statusText, Does.Contain(testOwned ? "测试自动记录" : "人工记录"));
            Assert.That(settings.IsEnabled, Is.True);
            var activeSettings = window.CreateConsoleSettings();
            try { Assert.That(((OnlineRecordingSettingsPanel)activeSettings.FindName("RecordingPanel")).IsEnabled, Is.False); }
            finally { activeSettings.Close(); }
            Assert.That(openFolder.IsEnabled, Is.False);
            Assert.That(((TextBlock)window.FindName("RecordingStatusText")).ToolTip?.ToString(),
                Does.Contain(".asc.meta.jsonl"));
            var stopped = testOwned ? await workspace.ReleaseTestRecordingAsync(lease!)
                : await workspace.StopRecordingAsync(workspace.RecordingSnapshot!.RecordingId);
            Assert.That(stopped.Succeeded, Is.True);
            typeof(OnlineCanWorkspaceControl).GetMethod("RefreshState",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.WorkspaceControl, null);
            Assert.That(start.IsEnabled, Is.True);
            Assert.That(stop.IsEnabled, Is.False);
            Assert.That(settings.IsEnabled, Is.True);
            Assert.That(openFolder.IsEnabled, Is.True);
            Assert.That(window.RecordingDirectory, Is.EqualTo(System.IO.Path.GetDirectoryName(volume)));
            var recorded = workspace.RecordingSnapshot!;
            Assert.That(((TextBlock)window.FindName("RecordingStatusText")).Text,
                Does.Contain(recorded.RecordingId.ToString("N")));
            Assert.That(((TextBlock)window.FindName("RecordingPathText")).Text, Is.EqualTo(volume));
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
            await composition.Workspace.ShutdownAsync();
            await pump.Completion;
            if (System.IO.File.Exists(volume)) System.IO.File.Delete(volume);
            System.IO.File.Delete(OnlineAscStandardCodec.MetadataPath(volume));
        }
    }

    [Test]
    public async Task SimplePeriodicSendIgnoresHiddenAdvancedSettingsAndStopsFromTheSamePanel()
    {
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability(),
            new SoftwarePeriodicTransmitCapability(
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(1),
                8,
                TimeSpan.FromMilliseconds(5),
                "Verified test scheduler."));
        var scenario = new VirtualDeviceScenario("simple-periodic", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        Assert.That((await composition.Workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That(
            (await composition.Workspace.ConfigureAndStartChannelAsync(
                new CanChannelConfiguration(
                    0,
                    CanProtocolType.ClassicCan,
                    500_000,
                    null,
                    CanChannelMode.Normal))).Succeeded,
            Is.True);
        Assert.That(composition.Workspace.UnlockChannel(0).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(composition.Workspace);

        try
        {
            ((ComboBox)window.FindName("PeriodicEndModeBox")).SelectedValue =
                PeriodicTransmitEndMode.Count;
            ((TextBox)window.FindName("PeriodicEndValueTextBox")).Text = "1";
            ((TextBox)window.FindName("PeriodicDelayTextBox")).Text = "999999";
            ((TextBox)window.FindName("PeriodMillisecondsTextBox")).Text = "25";

            var start = (Button)window.FindName("StartPeriodicButton");
            var stop = (Button)window.FindName("StopSelectedPeriodicButton");
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var run = composition.Workspace.GetTransmitRuns().Single();
            Assert.Multiple(() =>
            {
                Assert.That(run.EndMode, Is.EqualTo(PeriodicTransmitEndMode.Continuous));
                Assert.That(run.RequestedSendCount, Is.Zero);
                Assert.That(run.RequestedDuration, Is.EqualTo(TimeSpan.Zero));
                Assert.That(run.IsRunning, Is.True);
                Assert.That(stop.IsEnabled, Is.True);
            });

            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() =>
                composition.Workspace.GetTransmitRuns().Single().IsRunning == false);
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [SetUp]
    public void SetUp()
    {
        var application = Application.Current ?? new Application();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    [Test]
    public async Task ChannelChoiceSelectsTheSingleLiveDisplaySource()
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }), CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("single-display-source", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        for (var channel = 0; channel < 2; channel++)
        {
            Assert.That((await workspace.ConfigureAndStartChannelAsync(
                new CanChannelConfiguration(channel, CanProtocolType.ClassicCan,
                    500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        }

        var window = new OnlineCanConsoleWindow(workspace);
        var choice = (ComboBox)window.FindName("ChannelFilterBox");
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanWorkspaceControl)
            .GetField("_displayPump", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window.WorkspaceControl)!;
        try
        {
            Assert.That(choice.Items.Count, Is.EqualTo(2));
            Assert.That(choice.SelectedValue, Is.EqualTo(0));
            choice.SelectedValue = 1;
            Assert.Multiple(() =>
            {
                Assert.That(workspace.SelectedDisplayChannelIndex, Is.EqualTo(1));
                Assert.That(workspace.DisplaySource?.ChannelIndex, Is.EqualTo(1));
            });
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
            await composition.Workspace.ShutdownAsync();
            await pump.Completion;
        }
    }

    [Test]
    public async Task StreamLimitInputValidatesAndChangesWorkerCapacity()
    {
        await using var composition = OnlineCanCompositionRoot.Create(
            Array.Empty<ICanDeviceProvider>());
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanWorkspaceControl)
            .GetField("_displayPump", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window.WorkspaceControl)!;
        var settings = window.CreateConsoleSettings();
        var input = (TextBox)settings.FindName("ValueBox");
        try
        {
            await WaitUntilAsync(() => pump.Latest?.Capacity == 100_000);
            input.Text = "9999";
            Assert.That(settings.ValidateValue(), Is.False);
            Assert.That(pump.Latest!.Capacity, Is.EqualTo(100_000));

            input.Text = "500000";
            Assert.That(settings.ValidateValue(), Is.True);
            window.ApplyStreamCapacity(settings.Value);
            await WaitUntilAsync(() => pump.Latest?.Capacity == 500_000);
            Assert.That(input.Text, Is.EqualTo("500000"));
            Assert.That(pump.Model.RawFrameCapacity, Is.EqualTo(500_000));
            Assert.That(window.FindName("HistoryLimitTextBox"), Is.Null);
            Assert.That(window.FindName("ChartHistoryMinutesTextBox"), Is.Null);
            Assert.That(window.FindName("ConsoleSettingsButton"), Is.Not.Null);
            Assert.That(pump.Model.HistoryDuration, Is.EqualTo(TimeSpan.FromMinutes(30)));
        }
        finally
        {
            settings.Close();
            window.AllowApplicationClose();
            window.Close();
            await composition.Workspace.ShutdownAsync();
            await pump.Completion;
        }
    }

    [TestCase(1, 20, false)]
    [TestCase(1, 100, false)]
    [TestCase(200, 20, false)]
    [TestCase(200, 20, true)]
    [TestCase(200, 20, false, 15000)]
    public async Task LiveArrivalUpdatesVisibleRowsDuringContinuousInputWithoutManualRefresh(
        int batchSize, int intervalMs, bool aggregate, int durationMs = 1200)
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }), CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("live-display-latency", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(new[] { new VirtualCanDeviceProvider(scenario) });
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        Assert.That((await composition.Workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That((await composition.Workspace.ConfigureAndStartChannelAsync(
            new CanChannelConfiguration(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal))).Succeeded,
            Is.True);
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanWorkspaceControl)
            .GetField("_displayPump", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window.WorkspaceControl)!;
        try
        {
            var warmFrames = batchSize > 1 ? 25_000 : 128;
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(1, warmFrames)
                .Select(i => CanDeviceFrame.CreateClassicDataFrame(
                    0x321, CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await WaitUntilAsync(() => pump.LastSequence == warmFrames);
            if (aggregate) ((ComboBox)window.FindName("FrameViewModeBox")).SelectedIndex = 1;
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var rows = GetPrivateCollection(window, aggregate ? "_aggregateFrames" : "_frames");
            await WaitUntilAsync(() => rows.Count > 0);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var watch = Stopwatch.StartNew();
            var displayedChanges = 0;
            var displayedSequence = (long)rows[^1]!.GetType()
                .GetProperty(aggregate ? "LastSequence" : "Sequence")!.GetValue(rows[^1])!;
            var lastDisplayMs = 0.0;
            var largestGapMs = 0.0;
            var produced = warmFrames;
            var maximumLagFrames = 0L;
            var lastInputMs = 0.0;
            var maximumInputGapMs = 0.0;
            var gc2 = GC.CollectionCount(2);
            var allocatedBefore = GC.GetTotalAllocatedBytes();
            using var producer = new System.Threading.Timer(_ =>
            {
                var sequence = Interlocked.Add(ref produced, batchSize);
                scenario.EnqueueReceiveBatch(0, Enumerable.Range(sequence - batchSize + 1, batchSize)
                    .Select(i => CanDeviceFrame.CreateClassicDataFrame(
                        0x321, CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            }, null, 0, intervalMs);
            var loop = new System.Windows.Threading.DispatcherFrame();
            Action? input = null;
            input = () =>
            {
                var inputMs = watch.Elapsed.TotalMilliseconds;
                maximumInputGapMs = Math.Max(maximumInputGapMs, inputMs - lastInputMs);
                lastInputMs = inputMs;
                var latest = rows.Count == 0 ? 0 : (long)rows[^1]!.GetType()
                    .GetProperty(aggregate ? "LastSequence" : "Sequence")!.GetValue(rows[^1])!;
                if (latest > warmFrames)
                    maximumLagFrames = Math.Max(maximumLagFrames, Volatile.Read(ref produced) - latest);
                if (latest != displayedSequence)
                {
                    var now = watch.Elapsed.TotalMilliseconds;
                    largestGapMs = Math.Max(largestGapMs, now - lastDisplayMs);
                    lastDisplayMs = now;
                    displayedSequence = latest;
                    displayedChanges++;
                }
                if (watch.ElapsedMilliseconds >= durationMs)
                {
                    loop.Continue = false;
                    return;
                }
                Thread.Sleep(1);
                _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, input!);
            };
            _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, input);
            System.Windows.Threading.Dispatcher.PushFrame(loop);
            largestGapMs = Math.Max(largestGapMs, watch.Elapsed.TotalMilliseconds - lastDisplayMs);
            TestContext.Progress.WriteLine($"Live arrival ({batchSize} frames/{intervalMs}ms, aggregate={aggregate}): produced={produced}, consumed={pump.LastSequence}, displayed={displayedSequence}, updates={displayedChanges}, maximum display gap={largestGapMs:F1}ms, maximum lag={maximumLagFrames} frames");
            TestContext.Progress.WriteLine($"Duration={durationMs}ms, maximum input gap={maximumInputGapMs:F1}ms, Gen2 collections={GC.CollectionCount(2) - gc2}, process allocations={GC.GetTotalAllocatedBytes() - allocatedBefore:N0} bytes.");
            Assert.Multiple(() =>
            {
                Assert.That(pump.LastSequence, Is.GreaterThanOrEqualTo(10));
                Assert.That(displayedChanges, Is.GreaterThanOrEqualTo(8));
                Assert.That(largestGapMs, Is.LessThan(250), "Continuous input must not starve the frame display.");
                Assert.That(maximumInputGapMs, Is.LessThan(250), "Periodic work must not block input processing.");
                Assert.That(maximumLagFrames, Is.LessThanOrEqualTo((int)Math.Ceiling(250.0 / intervalMs) * batchSize),
                    "The table must show recent frames, not just animate an old backlog.");
            });
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
            await composition.Workspace.ShutdownAsync();
            await pump.Completion;
        }
    }

    [Test]
    public async Task LoadedViewportKeepsRowObjectsAndDoesNotBlockInputWhileHistoryAdvances()
    {
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CanDataAnalyse.App;component/Resources/Localization/Strings.zh-CN.xaml", UriKind.Relative)
        });
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanWorkspaceControl).GetField("_displayPump", flags)!.GetValue(window.WorkspaceControl)!;
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ((System.Windows.Threading.DispatcherTimer)typeof(OnlineCanWorkspaceControl)
                .GetField("_refreshTimer", flags)!.GetValue(window.WorkspaceControl)!).Stop();
            ((OnlineDisplayRefreshScheduler)typeof(OnlineCanWorkspaceControl)
                .GetField("_displayRefresh", flags)!.GetValue(window.WorkspaceControl)!).SetEnabled(false);
            var apply = typeof(OnlineCanWorkspaceControl).GetMethod("ApplyDisplayPage", flags)!;
            var grid = (DataGrid)window.FindName("FrameGrid");
            var pageSize = OnlineCanWorkspaceControl.VisibleRowCapacity(grid);
            var rows = GetPrivateCollection(window, "_frames");
            var resetCount = 0;
            ((INotifyCollectionChanged)rows).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resetCount++;
            };
            object? firstRow = null;
            var inputLatencies = new List<double>();
            for (var batch = 0; batch < 24; batch++)
            {
                var frames = Enumerable.Range(20_001 + batch * 1000, pageSize)
                    .Select(i => OnlineCanDisplayModelTests.Frame(i)).ToArray();
                var watch = Stopwatch.StartNew();
                double inputLatency = -1;
                _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                    new Action(() => inputLatency = watch.Elapsed.TotalMilliseconds));
                apply.Invoke(window.WorkspaceControl, new object[] {
                    new OnlineDisplayPage(batch, 0, 20_000, 20_000 - pageSize, frames, []),
                    Environment.TickCount64 });
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (batch >= 4) inputLatencies.Add(inputLatency);
                if (firstRow is null) firstRow = rows[0];
                else Assert.That(rows[0], Is.SameAs(firstRow));
            }
            var p95 = inputLatencies.Order().ElementAt((int)(inputLatencies.Count * 0.95) - 1);
            TestContext.Progress.WriteLine($"Loaded WPF viewport: rows={rows.Count}, history=20000, resets={resetCount}, input p95={p95:F2}ms, max={inputLatencies.Max():F2}ms");
            Assert.Multiple(() =>
            {
                Assert.That(resetCount, Is.Zero);
                Assert.That(inputLatencies, Is.All.GreaterThanOrEqualTo(0));
                Assert.That(p95, Is.LessThan(150), "Loaded WPF input must not wait for processing the full history.");
                Assert.That(inputLatencies.Max(), Is.LessThan(500));
            });
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            var path = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "online-console-viewport.png");
            using (var stream = System.IO.File.Create(path)) encoder.Save(stream);
            TestContext.Progress.WriteLine(path);
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
            await composition.Workspace.ShutdownAsync();
            await pump.Completion;
        }
    }

    [TestCase(1000, 620, "zh-CN", false)]
    [TestCase(1000, 620, "en-US", false)]
    [TestCase(1280, 760, "zh-CN", false)]
    [TestCase(1280, 760, "en-US", false)]
    [TestCase(1000, 620, "zh-CN", true)]
    [TestCase(1000, 620, "en-US", true)]
    [TestCase(1280, 760, "zh-CN", true)]
    [TestCase(1280, 760, "en-US", true)]
    public async Task CompactConnectedLayoutKeepsCommandsInsideTheWindow(int width, int height, string language, bool alertAndRecording)
    {
        var previousLocalization = LocalizationRuntime.IsInitialized ? LocalizationRuntime.Current : null;
        LocalizationRuntime.Initialize(new LocalizationService(Application.Current.Resources,
            language == "en-US" ? AppLanguage.English : AppLanguage.SimplifiedChinese));
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed([500_000]), CreateTimestampCapability());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(new VirtualDeviceScenario("compact-layout", capabilities))]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).First())).Succeeded, Is.True);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"integrity-layout-{Guid.NewGuid():N}.asc");
        if (alertAndRecording)
        {
            Assert.That((await workspace.StartRecordingAsync(new(path, MinimumFreeBytes: 0, EnableTimeRotation: false))).Succeeded, Is.True);
            workspace.ActiveSession!.ReportRecordingDiagnostic(new(CanSessionDiagnosticCode.RecordingBacklog,
                "Recording queue backlog.", DateTimeOffset.Now));
        }
        var window = new OnlineCanConsoleWindow(workspace) { Width = width, Height = height, FontSize = 16 };
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/CanDataAnalyse.App;component/Resources/Localization/Strings.{language}.xaml", UriKind.Relative)
        });
        var buttons = new Style(typeof(Button));
        buttons.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 4, 10, 4)));
        buttons.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 26.0));
        window.Resources[typeof(Button)] = buttons;
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var root = (FrameworkElement)window.Content;
            Assert.That(window.FindName("StopAllSendingButton"), Is.Null);
            var previousRight = 0.0;
            var previousTop = -1.0;
            foreach (var name in new[] { "RefreshDevicesButton", "DeviceComboBox", "DeviceStateBadge", "ConnectButton",
                         "DisconnectButton", "DeviceInfoButton", "ConsoleSettingsButton" })
            {
                var control = (FrameworkElement)window.FindName(name);
                var origin = control.TranslatePoint(new Point(), root);
                Assert.That(control.IsVisible, Is.True, name);
                if (origin.Y > previousTop + control.ActualHeight * 0.5) previousRight = 0;
                Assert.That(origin.X, Is.GreaterThanOrEqualTo(previousRight - 0.5), $"{name} overlaps another command.");
                Assert.That(origin.X + control.ActualWidth, Is.LessThanOrEqualTo(root.ActualWidth + 0.5), $"{name} is clipped.");
                previousRight = origin.X + control.ActualWidth;
                previousTop = origin.Y;
            }
            var frameGrid = (DataGrid)window.FindName("FrameGrid");
            // An active recording already shows its path on a separate row.
            var minimumRows = (width == 1000 ? 6 : 11) - (alertAndRecording ? 1 : 0);
            Assert.That(OnlineCanWorkspaceControl.VisibleRowCapacity(frameGrid), Is.GreaterThanOrEqualTo(minimumRows),
                "Wrapped toolbars must still leave usable receive rows at the minimum window size.");
            Assert.That(((Button)window.FindName("StartCan1Button")).IsVisible, Is.False);
            Assert.That(((Button)window.FindName("UnlockCan2Button")).IsVisible, Is.False);
            Assert.That(((TextBlock)window.FindName("RecordingPathText")).Visibility,
                Is.EqualTo(alertAndRecording ? Visibility.Visible : Visibility.Collapsed));
            if (alertAndRecording)
            {
                var badge = (FrameworkElement)window.FindName("IntegrityBadge");
                var ack = (Button)window.FindName("AcknowledgeIntegrityAlertButton");
                var total = (FrameworkElement)window.FindName("TotalStatisticsText");
                var queue = (TextBlock)window.FindName("RecordingQueueText");
                Assert.That(ack.IsVisible, Is.True);
                Assert.That(ack.TranslatePoint(new Point(), root).X,
                    Is.GreaterThanOrEqualTo(badge.TranslatePoint(new Point(), root).X + badge.ActualWidth));
                Assert.That(ack.TranslatePoint(new Point(), root).X + ack.ActualWidth,
                    Is.LessThanOrEqualTo(total.TranslatePoint(new Point(), root).X));
                Assert.That(queue.IsVisible, Is.True);
                Assert.That(queue.Text, Does.Contain("65,536"));
                Assert.That(queue.TranslatePoint(new Point(), root).X + queue.ActualWidth,
                    Is.LessThanOrEqualTo(root.ActualWidth));
            }
            var converter = new CanDataAnalyse.App.Controls.LucideGeometryConverter();
            foreach (var icon in new[] { CanDataAnalyse.App.Controls.ButtonIcon.Settings, CanDataAnalyse.App.Controls.ButtonIcon.Play,
                         CanDataAnalyse.App.Controls.ButtonIcon.Stop, CanDataAnalyse.App.Controls.ButtonIcon.Send })
                Assert.That(((System.Windows.Media.Geometry)converter.Convert(icon, typeof(System.Windows.Media.Geometry), null!,
                    System.Globalization.CultureInfo.InvariantCulture)).IsEmpty(), Is.False, $"Missing icon {icon}.");
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            var outputDirectory = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "outputs", "icon-redesign", "screenshots");
            System.IO.Directory.CreateDirectory(outputDirectory);
            using var output = System.IO.File.Create(System.IO.Path.Combine(outputDirectory,
                $"online-console-compact-{width}-{language}-{alertAndRecording}-{Guid.NewGuid():N}.png"));
            encoder.Save(output);
        }
        finally
        {
            window.AllowApplicationClose(); window.Close();
            if (alertAndRecording)
            {
                await workspace.StopRecordingAsync(workspace.RecordingSnapshot!.RecordingId);
                var volume = workspace.RecordingSnapshot!.CurrentPath;
                System.IO.File.Delete(volume);
                System.IO.File.Delete(OnlineAscStandardCodec.MetadataPath(volume));
            }
            LocalizationRuntime.ChangeLanguage(previousLocalization?.CurrentLanguage ?? AppLanguage.SimplifiedChinese);
            if (previousLocalization is not null) LocalizationRuntime.Initialize(previousLocalization);
        }
    }

    [Test]
    public void DeviceInfoShowsDeclaredSoftwarePeriodicCapabilityWithoutClaimingVerifiedJitter()
    {
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability(),
            new SoftwarePeriodicTransmitCapability(
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(1),
                8));
        var device = new CanDeviceDescriptor(
            "test",
            "test:0",
            "Test adapter",
            capabilities,
            new CanDeviceVersionInfo("HW", "SN", "1", "2", "3", "4"));

        var text = OnlineCanWorkspaceControl.BuildDeviceInfoText(device);
        var presentation = OnlineCanWorkspaceControl.BuildDeviceInfoPresentation(device);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("10"));
            Assert.That(text, Does.Contain("1000"));
            Assert.That(text, Does.Contain("8"));
            Assert.That(text, Does.Contain("尚未完成受控总线实物验证"));
            Assert.That(text, Does.Not.Contain("已验证 ≤"));
            Assert.That(text, Does.Contain("设备相对时间"));
            Assert.That(text, Does.Contain("1"));
            Assert.That(text, Does.Not.Contain("电脑本地时间"));
            Assert.That(presentation.IdentityFields, Has.Count.EqualTo(5));
            Assert.That(presentation.VersionFields, Has.Count.EqualTo(6));
            Assert.That(presentation.CapabilityFields, Has.Count.EqualTo(4));
            Assert.That(presentation.CapabilityFields[2].Value, Is.EqualTo("不支持软件控制"));
            Assert.That(presentation.CapabilityFields.Last().Value, Is.EqualTo("--"));
        });
    }

    [Test]
    public void AggregateKeySeparatesDataAndRemoteFramesWithTheSameIdentifier()
    {
        var timestamp = DateTimeOffset.Parse("2026-09-15T10:00:00+08:00");
        var data = CreateOnlineFrame(
            1,
            timestamp,
            CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 1 }));
        var remote = CreateOnlineFrame(
            2,
            timestamp,
            CanFrame.CreateClassicRemoteFrame(0, 0x123, CanFrameFormat.Standard, 1));

        Assert.That(
            OnlineCanWorkspaceControl.OnlineAggregateKey.From(data),
            Is.Not.EqualTo(OnlineCanWorkspaceControl.OnlineAggregateKey.From(remote)));
    }

    [TestCase(double.MaxValue)]
    [TestCase(1e300)]
    public void ExtremePeriodicTimeValuesAreRejectedWithoutThrowing(double value)
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                OnlineCanWorkspaceControl.TryCreateTimeSpanFromMilliseconds(
                    value,
                    allowZero: false,
                    out _),
                Is.False);
            Assert.That(
                OnlineCanWorkspaceControl.TryCreateTimeSpanFromSeconds(
                    value,
                    allowZero: false,
                    out _),
                Is.False);
        });
    }

    [Test]
    public void AggregateRowTracksRecentPeriodAndExpiresChangedByteHighlight()
    {
        var timestamp = DateTimeOffset.Parse("2026-09-15T10:00:00+08:00");
        var first = CreateOnlineFrame(
            1,
            timestamp,
            CanFrame.CreateClassicDataFrame(0, 0x321, CanFrameFormat.Standard, new byte[] { 0x11, 0x22 }));
        var second = CreateOnlineFrame(
            2,
            timestamp.AddMilliseconds(100),
            CanFrame.CreateClassicDataFrame(0.1, 0x321, CanFrameFormat.Standard, new byte[] { 0x11, 0x33 }));
        var row = OnlineCanWorkspaceControl.OnlineAggregateFrameRow.From(first);

        var model = new OnlineCanDisplayModel();
        model.Append([first, second], 1_000);
        row.ApplySnapshot(model.Read(new(Aggregate: true), 0).Aggregates.Single(), 1_000);

        Assert.Multiple(() =>
        {
            Assert.That(row.Count, Is.EqualTo(2));
            Assert.That(row.LastSequence, Is.EqualTo(2));
            Assert.That(row.PeriodText, Does.Contain("100"));
            Assert.That(row.LastTimeText, Does.Not.Contain("2026"));
            Assert.That(row.DataBytes[0].IsChanged, Is.False);
            Assert.That(row.DataBytes[1].Text, Is.EqualTo("33"));
            Assert.That(row.DataBytes[1].IsChanged, Is.True);
            Assert.That(row.ClearExpiredHighlights(1_749), Is.True);
            Assert.That(row.ClearExpiredHighlights(1_750), Is.False);
        });
    }

    [Test]
    public void AggregatePeriodUsesDeclaredDeviceTimestampResolution()
    {
        var timestamp = DateTimeOffset.Parse("2026-09-15T10:00:00+08:00");
        var first = CreateOnlineFrame(
            1,
            timestamp,
            CanFrame.CreateClassicDataFrame(0, 0x321, CanFrameFormat.Standard, new byte[] { 0x11 }),
            timestampResolutionSeconds: 0.0001);
        var second = CreateOnlineFrame(
            2,
            timestamp.AddTicks(1_000),
            CanFrame.CreateClassicDataFrame(0.0001, 0x321, CanFrameFormat.Standard, new byte[] { 0x22 }),
            timestampResolutionSeconds: 0.0001);
        var row = OnlineCanWorkspaceControl.OnlineAggregateFrameRow.From(first);

        var model = new OnlineCanDisplayModel();
        model.Append([first, second], 1_000);
        row.ApplySnapshot(model.Read(new(Aggregate: true), 0).Aggregates.Single(), 1_000);

        Assert.That(row.PeriodText, Is.EqualTo("0.1 ms"));
    }

    [Test]
    public async Task DisplayPumpKeepsUpWithoutUiAndRefreshOnlyUpdatesStableViewportRows()
    {
        var clock = new FakeHostClock();
        var capabilities = new CanDeviceCapabilities(
            2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }), CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("console-display", capabilities, clock: clock);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { new VirtualCanDeviceProvider(scenario) }, clock);
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        Assert.That((await composition.Workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That((await composition.Workspace.ConfigureAndStartChannelAsync(
            new CanChannelConfiguration(0, CanProtocolType.ClassicCan, 500_000, null,
                CanChannelMode.Normal))).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanWorkspaceControl)
            .GetField("_displayPump", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window.WorkspaceControl)!;
        var rows = GetPrivateCollection(window, "_frames");
        var aggregates = GetPrivateCollection(window, "_aggregateFrames");
        var resets = 0;
        ((INotifyCollectionChanged)rows).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
        };
        var tick = typeof(OnlineCanWorkspaceControl)
            .GetMethod("RefreshTimer_Tick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        try
        {
            window.ApplyStreamCapacity(20_000);
            await WaitUntilAsync(() => pump.Latest?.Capacity == 20_000);
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(0, 25_000)
                .Select(i => CanDeviceFrame.CreateClassicDataFrame(0x321,
                    CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await WaitUntilAsync(() => pump.Latest?.Frames.LastOrDefault()?.SessionSequence == 25_000);
            tick.Invoke(window.WorkspaceControl, new object?[] { null, EventArgs.Empty });
            var firstRow = rows[0];
            Assert.Multiple(() =>
            {
                Assert.That(pump.Latest!.TotalCount, Is.EqualTo(20_000));
                Assert.That(rows.Count, Is.InRange(1, 128));
                Assert.That(resets, Is.Zero);
                Assert.That(composition.Workspace.PendingDisplayFrameCount, Is.Zero);
            });
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(25_000, 1_000)
                .Select(i => CanDeviceFrame.CreateClassicDataFrame(0x321,
                    CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await WaitUntilAsync(() => pump.Latest?.Frames.LastOrDefault()?.SessionSequence == 26_000);
            tick.Invoke(window.WorkspaceControl, new object?[] { null, EventArgs.Empty });
            Assert.That(rows[0], Is.SameAs(firstRow));
            Assert.That(resets, Is.Zero);
            var scroll = (System.Windows.Controls.Primitives.ScrollBar)window.FindName("DisplayHistoryScrollBar");
            scroll.Value = 4000;
            await WaitUntilAsync(() => pump.Latest?.Frames.FirstOrDefault()?.SessionSequence == 10_001);
            tick.Invoke(window.WorkspaceControl, new object?[] { null, EventArgs.Empty });
            Assert.That(((CheckBox)window.FindName("PauseAutoScrollCheckBox")).IsChecked, Is.True);
            var historyRevision = pump.Latest!.Revision;
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(26_000, 1_000)
                .Select(i => CanDeviceFrame.CreateClassicDataFrame(0x321,
                    CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await WaitUntilAsync(() => pump.LastSequence == 27_000 && pump.Latest?.Revision > historyRevision);
            Assert.That(pump.Latest!.Frames[0].SessionSequence, Is.EqualTo(10_001));
            ((CheckBox)window.FindName("PauseAutoScrollCheckBox")).IsChecked = false;
            await WaitUntilAsync(() => pump.Latest?.Frames.LastOrDefault()?.SessionSequence == 27_000);
            tick.Invoke(window.WorkspaceControl, new object?[] { null, EventArgs.Empty });
            ((TextBox)window.FindName("IdFilterTextBox")).Text = "FFFFFF";
            await WaitUntilAsync(() => pump.Latest?.TotalCount == 0);
            tick.Invoke(window.WorkspaceControl, new object?[] { null, EventArgs.Empty });
            Assert.That(rows.Count, Is.Zero);
            ((TextBox)window.FindName("IdFilterTextBox")).Text = "";
            ((ComboBox)window.FindName("FrameViewModeBox")).SelectedIndex = 1;
            await WaitUntilAsync(() => pump.Latest?.Aggregates.Length == 1);
            tick.Invoke(window.WorkspaceControl, new object?[] { null, EventArgs.Empty });
            Assert.That(((OnlineCanWorkspaceControl.OnlineAggregateFrameRow)aggregates[0]!).Count,
                Is.EqualTo(27_000), "Aggregation must count frames while viewing the stream or browsing history.");
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
            await composition.Workspace.ShutdownAsync();
            await pump.Completion;
        }
    }

    [Test]
    public async Task SingleSendUsesDedicatedBusyStateWithoutRefreshingTheWholeConsole()
    {
        var clock = new FakeHostClock();
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("console-send-once", capabilities, clock: clock)
            .SetSendDelay(0, TimeSpan.FromMilliseconds(250));
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { new VirtualCanDeviceProvider(scenario) },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        Assert.That((await composition.Workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That(
            (await composition.Workspace.ConfigureAndStartChannelAsync(
                new CanChannelConfiguration(
                    0,
                    CanProtocolType.ClassicCan,
                    500_000,
                    null,
                    CanChannelMode.Normal))).Succeeded,
            Is.True);
        Assert.That(composition.Workspace.UnlockChannel(0).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(composition.Workspace);
        var windowType = typeof(OnlineCanWorkspaceControl);
        var sendButton = (Button)window.FindName("SendOnceButton");

        try
        {
            windowType
                .GetMethod("SendOnce_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window.WorkspaceControl, new object?[] { sendButton, new RoutedEventArgs() });
            await WaitUntilAsync(() => scenario.SendCallCount == 1);

            Assert.Multiple(() =>
            {
                Assert.That(
                    windowType.GetField("_sendOncePending", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(window.WorkspaceControl),
                    Is.True);
                Assert.That(
                    windowType.GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(window.WorkspaceControl),
                    Is.False,
                    "A single send must not put the whole console into its expensive global busy state.");
                Assert.That(sendButton.IsEnabled, Is.False);
            });

            await WaitUntilAsync(() =>
                windowType.GetField("_sendOncePending", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(window.WorkspaceControl) is false);
            Assert.That(sendButton.IsEnabled, Is.True);
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [Test]
    public async Task ConsoleConfigurationStagesChannelParametersAndCommitsOnlyAfterValidation()
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed([250_000, 500_000]), CreateTimestampCapability());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(new VirtualDeviceScenario("settings", capabilities))]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).First())).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(workspace);
        var bitrate = (ComboBox)window.FindName("Can1BitrateBox");
        var code = (TextBox)window.FindName("Can1AcceptanceCodeBox");
        var settings = window.CreateConsoleSettings();
        try
        {
            Assert.That(((Button)window.FindName("AdvancedFilterButton")).Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(window.FindName("RecordingSettingsButton"), Is.Null);
            Assert.That(bitrate.Visibility, Is.EqualTo(Visibility.Collapsed));
            var panel = settings.FirstChannel;
            Assert.That(panel.IsEnabled, Is.True);
            ((ComboBox)panel.FindName("BitrateBox")).SelectedValue = 250_000;
            var stagedCode = (TextBox)panel.FindName("AcceptanceCodeBox");
            stagedCode.Text = "invalid";
            Assert.That(settings.ValidateValue(), Is.False);
            Assert.That(bitrate.SelectedValue, Is.EqualTo(500_000));
            Assert.That(code.Text, Is.EqualTo("0x00000000"));
            stagedCode.Text = "0x00000123";
            Assert.That(settings.ValidateValue(), Is.True);
            Assert.That(bitrate.SelectedValue, Is.EqualTo(500_000), "Validating or canceling must not apply staged edits.");
            window.ApplyConsoleSettings(settings);
            Assert.That(bitrate.SelectedValue, Is.EqualTo(250_000));
            Assert.That(code.Text, Is.EqualTo("0x00000123"));
        }
        finally { settings.Close(); window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task ConfigurationStartsAndStopsBothChannelsWithoutASeparateUnlock()
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal, CanChannelMode.ListenOnly },
            CanBitrateCapabilities.Fixed([500_000]), CreateTimestampCapability());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(new VirtualDeviceScenario("settings-start-stop", capabilities))]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(workspace);
        var settings = window.CreateConsoleSettings();
        try
        {
            Assert.That((await settings.FirstChannel.StartAsync()).Succeeded, Is.True);
            Assert.That(settings.FirstChannel.CanEdit, Is.False);
            Assert.That(((Button)settings.FirstChannel.FindName("StopChannelButton")).IsEnabled, Is.True);
            Assert.That(((Button)window.FindName("SendOnceButton")).IsEnabled, Is.True);
            Assert.That(workspace.ActiveSession!.GetSnapshot().Channels[0].IsTransmitUnlocked, Is.True);
            ((ComboBox)settings.SecondChannel.FindName("ModeBox")).SelectedValue = CanChannelMode.ListenOnly;
            Assert.That((await settings.SecondChannel.StartAsync()).Succeeded, Is.True);
            Assert.That(workspace.ActiveSession.GetSnapshot().Channels[1].IsTransmitUnlocked, Is.False);
            Assert.That((await settings.FirstChannel.StopAsync()).Succeeded, Is.True);
            Assert.That(settings.FirstChannel.CanEdit, Is.True);
            Assert.That(workspace.ActiveSession.GetSnapshot().Channels[1].State, Is.EqualTo(CanChannelState.Running));
            Assert.That(((Button)window.FindName("SendOnceButton")).IsEnabled, Is.False);
            Assert.That(((Button)window.FindName("StartCan1Button")).IsVisible, Is.False);
            Assert.That(((Button)window.FindName("UnlockCan1Button")).IsVisible, Is.False);
        }
        finally { settings.Close(); window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task FailedChannelConfigurationDoesNotSaveStagedValuesOrOtherPages()
    {
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed([250_000, 500_000]), CreateTimestampCapability());
        var scenario = new VirtualDeviceScenario("settings-failed-start", capabilities)
            .SetConfigureResult(0, CanOperationResult.Failure(CanDeviceErrorCode.ConfigurationNotSupported));
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(workspace);
        var settings = window.CreateConsoleSettings();
        try
        {
            ((ComboBox)settings.FirstChannel.FindName("BitrateBox")).SelectedValue = 250_000;
            ((ComboBox)settings.SecondChannel.FindName("BitrateBox")).SelectedValue = 250_000;
            ((TextBox)settings.FindName("ValueBox")).Text = "20000";
            Assert.That((await settings.FirstChannel.StartAsync()).Succeeded, Is.False);
            Assert.That(((ComboBox)window.FindName("Can1BitrateBox")).SelectedValue, Is.EqualTo(500_000));
            Assert.That(((ComboBox)window.FindName("Can2BitrateBox")).SelectedValue, Is.EqualTo(500_000));
            Assert.That(((TextBlock)settings.FirstChannel.FindName("OperationErrorText")).Text, Is.Not.Empty);
            scenario.SetConfigureResult(0, CanOperationResult.Success());
            Assert.That((await settings.FirstChannel.StartAsync()).Succeeded, Is.True);
            Assert.That(((ComboBox)window.FindName("Can1BitrateBox")).SelectedValue, Is.EqualTo(250_000));
            Assert.That(((ComboBox)window.FindName("Can2BitrateBox")).SelectedValue, Is.EqualTo(500_000));
            Assert.That(workspace.DisplayPump.Model.RawFrameCapacity, Is.EqualTo(100_000));
        }
        finally { settings.Close(); window.AllowApplicationClose(); window.Close(); }
    }

    [Test]
    public async Task ConsoleExposesStreamAggregateViewsAndAdvancedAcceptanceFilters()
    {
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { new VirtualCanDeviceProvider() },
            new FakeHostClock(),
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var window = new OnlineCanConsoleWindow(composition.Workspace);

        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(window.FindName("FrameViewModeBox"), Is.Not.Null);
                Assert.That(window.FindName("FrameGrid"), Is.Not.Null);
                Assert.That(window.FindName("AggregateFrameGrid"), Is.Not.Null);
                Assert.That(window.FindName("AdvancedFilterButton"), Is.Not.Null);
                Assert.That(window.FindName("AdvancedFilterPopup"), Is.Not.Null);
                Assert.That(window.FindName("Can1AcceptanceCodeBox"), Is.Not.Null);
                Assert.That(window.FindName("Can1AcceptanceMaskBox"), Is.Not.Null);
                Assert.That(window.FindName("Can1AcceptanceModeBox"), Is.Not.Null);
                Assert.That(window.FindName("Can2AcceptanceCodeBox"), Is.Not.Null);
                Assert.That(window.FindName("Can2AcceptanceMaskBox"), Is.Not.Null);
                Assert.That(window.FindName("Can2AcceptanceModeBox"), Is.Not.Null);
            });
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [Test]
    public async Task DeclaredPeriodicCapabilityEnablesPeriodicStartAfterUnlock()
    {
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability(),
            new SoftwarePeriodicTransmitCapability(
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(1),
                8));
        var scenario = new VirtualDeviceScenario("unverified-periodic", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        Assert.That((await composition.Workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That(
            (await composition.Workspace.ConfigureAndStartChannelAsync(
                new CanChannelConfiguration(
                    0,
                    CanProtocolType.ClassicCan,
                    500_000,
                    null,
                    CanChannelMode.Normal))).Succeeded,
            Is.True);
        Assert.That(composition.Workspace.UnlockChannel(0).Succeeded, Is.True);
        var window = new OnlineCanConsoleWindow(composition.Workspace);

        try
        {
            var startPeriodic = (Button)window.FindName("StartPeriodicButton");
            var sendOnce = (Button)window.FindName("SendOnceButton");

            Assert.Multiple(() =>
            {
                Assert.That(startPeriodic.IsEnabled, Is.True);
                Assert.That(startPeriodic.ToolTip, Is.Null);
                Assert.That(sendOnce.IsEnabled, Is.True);
            });
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [Test]
    public async Task CompletedTransmitRunsCanBeReleasedIndividuallyOrClearedTogether()
    {
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability(),
            new SoftwarePeriodicTransmitCapability(
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(1),
                8,
                TimeSpan.FromMilliseconds(5),
                "Verified test scheduler."));
        var scenario = new VirtualDeviceScenario("completed-history", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        Assert.That((await composition.Workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That(
            (await composition.Workspace.ConfigureAndStartChannelAsync(
                new CanChannelConfiguration(
                    0,
                    CanProtocolType.ClassicCan,
                    500_000,
                    null,
                    CanChannelMode.Normal))).Succeeded,
            Is.True);
        Assert.That(composition.Workspace.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "completed",
            new CanSendRequest(
                0,
                CanDeviceFrame.CreateClassicDataFrame(
                    0x123,
                    CanFrameFormat.Standard,
                    new byte[] { 1 })),
            TimeSpan.FromMilliseconds(10),
            PeriodicTransmitEndMode.Count,
            1,
            TimeSpan.Zero,
            TimeSpan.Zero);
        Assert.That(composition.Workspace.StartPeriodic(definition).Succeeded, Is.True);
        await WaitUntilAsync(() =>
            composition.Workspace.GetTransmitRuns().Single().IsRunning == false);
        var secondDefinition = definition with
        {
            Id = Guid.NewGuid(),
            Name = "completed-two",
        };
        Assert.That(composition.Workspace.StartPeriodic(secondDefinition).Succeeded, Is.True);
        await WaitUntilAsync(() =>
            composition.Workspace.GetTransmitRuns() is { Count: 2 } runs &&
            runs.All(run => !run.IsRunning));
        var window = new OnlineCanConsoleWindow(composition.Workspace);

        try
        {
            var grid = (DataGrid)window.FindName("TransmitRunsGrid");
            var releaseSelected = (Button)window.FindName(
                "ReleaseSelectedCompletedTransmitRunButton");
            var clear = (Button)window.FindName("ClearCompletedTransmitRunsButton");
            grid.SelectedItem = grid.Items[0];

            Assert.That(releaseSelected.IsEnabled, Is.True);
            releaseSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.That(composition.Workspace.GetTransmitRuns(), Has.Count.EqualTo(1));
            Assert.That(clear.IsEnabled, Is.True);

            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.That(composition.Workspace.GetTransmitRuns(), Is.Empty);
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    [Test]
    public async Task ShowingConsoleDoesNotWaitForSlowSynchronousDeviceScan()
    {
        var provider = new SlowSynchronousProvider(TimeSpan.FromMilliseconds(1500));
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            new FakeHostClock(),
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var window = new OnlineCanConsoleWindow(composition.Workspace);

        try
        {
            var stopwatch = Stopwatch.StartNew();
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
            stopwatch.Stop();

            Assert.Multiple(() =>
            {
                Assert.That(window.IsVisible, Is.True);
                Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)));
            });

            await Task.Delay(1600);
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
    }

    private sealed class SlowSynchronousProvider : ICanDeviceProvider
    {
        private readonly TimeSpan _delay;

        public SlowSynchronousProvider(TimeSpan delay)
        {
            _delay = delay;
        }

        public CanAdapterDescriptor Adapter { get; } = new("slow-window", "Slow window provider");

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken)
        {
            Thread.Sleep(_delay);
            return ValueTask.FromResult<IReadOnlyList<CanDeviceDescriptor>>(
                Array.Empty<CanDeviceDescriptor>());
        }

        public ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken) =>
            ValueTask.FromException<ICanDeviceConnection>(new CanDeviceOperationException(
                new CanDeviceError(
                    CanDeviceErrorCode.DeviceNotFound,
                    string.Empty,
                    string.Empty,
                    false)));
    }

    private static OnlineCanFrame CreateOnlineFrame(
        long sequence,
        DateTimeOffset timestamp,
        CanFrame frame,
        double timestampResolutionSeconds = 0.001) =>
        new(
            Guid.Empty,
            "test",
            "test:0",
            0,
            CanFrameDirection.Receive,
            timestamp,
            sequence,
            (ulong)sequence,
            "test:device",
            0,
            frame.TimestampSeconds,
            timestampResolutionSeconds,
            sequence,
            0,
            sequence,
            frame);

    private static CanDeviceTimestampCapability CreateTimestampCapability() =>
        CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: true,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DeviceOpen);

    private static IList GetPrivateCollection(object instance, string fieldName)
    {
        if (instance is OnlineCanConsoleWindow window) instance = window.WorkspaceControl;
        return (IList)instance.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }
}
