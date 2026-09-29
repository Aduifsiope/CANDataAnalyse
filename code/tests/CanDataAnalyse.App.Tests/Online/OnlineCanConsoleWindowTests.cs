using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineCanConsoleWindowTests
{
    [SetUp]
    public void SetUp()
    {
        var application = Application.Current ?? new Application();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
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
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanConsoleWindow)
            .GetField("_displayPump", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        try
        {
            var warmFrames = batchSize > 1 ? 25_000 : 0;
            if (warmFrames != 0)
            {
                scenario.EnqueueReceiveBatch(0, Enumerable.Range(1, warmFrames)
                    .Select(i => CanDeviceFrame.CreateClassicDataFrame(
                        0x321, CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
                await WaitUntilAsync(() => pump.LastSequence == warmFrames);
            }
            if (aggregate) ((ComboBox)window.FindName("FrameViewModeBox")).SelectedIndex = 1;
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var rows = GetPrivateCollection(window, aggregate ? "_aggregateFrames" : "_frames");
            var watch = Stopwatch.StartNew();
            var displayedChanges = 0;
            var displayedSequence = 0L;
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
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanConsoleWindow).GetField("_displayPump", flags)!.GetValue(window)!;
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ((System.Windows.Threading.DispatcherTimer)typeof(OnlineCanConsoleWindow)
                .GetField("_refreshTimer", flags)!.GetValue(window)!).Stop();
            ((OnlineDisplayRefreshScheduler)typeof(OnlineCanConsoleWindow)
                .GetField("_displayRefresh", flags)!.GetValue(window)!).SetEnabled(false);
            var apply = typeof(OnlineCanConsoleWindow).GetMethod("ApplyDisplayPage", flags)!;
            var grid = (DataGrid)window.FindName("FrameGrid");
            var pageSize = Math.Clamp((int)((grid.ActualHeight - 55) / 28), 1, 128);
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
                apply.Invoke(window, new object[] {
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
            await pump.Completion;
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

        var text = OnlineCanConsoleWindow.BuildDeviceInfoText(device);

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
            OnlineCanConsoleWindow.OnlineAggregateKey.From(data),
            Is.Not.EqualTo(OnlineCanConsoleWindow.OnlineAggregateKey.From(remote)));
    }

    [TestCase(double.MaxValue)]
    [TestCase(1e300)]
    public void ExtremePeriodicTimeValuesAreRejectedWithoutThrowing(double value)
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                OnlineCanConsoleWindow.TryCreateTimeSpanFromMilliseconds(
                    value,
                    allowZero: false,
                    out _),
                Is.False);
            Assert.That(
                OnlineCanConsoleWindow.TryCreateTimeSpanFromSeconds(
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
        var row = OnlineCanConsoleWindow.OnlineAggregateFrameRow.From(first);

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
        var row = OnlineCanConsoleWindow.OnlineAggregateFrameRow.From(first);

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
        var pump = (OnlineCanDisplayPump)typeof(OnlineCanConsoleWindow)
            .GetField("_displayPump", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var rows = GetPrivateCollection(window, "_frames");
        var aggregates = GetPrivateCollection(window, "_aggregateFrames");
        var resets = 0;
        ((INotifyCollectionChanged)rows).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
        };
        var tick = typeof(OnlineCanConsoleWindow)
            .GetMethod("RefreshTimer_Tick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        try
        {
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(0, 25_000)
                .Select(i => CanDeviceFrame.CreateClassicDataFrame(0x321,
                    CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await WaitUntilAsync(() => pump.Latest?.Frames.LastOrDefault()?.SessionSequence == 25_000);
            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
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
            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            Assert.That(rows[0], Is.SameAs(firstRow));
            Assert.That(resets, Is.Zero);
            var scroll = (System.Windows.Controls.Primitives.ScrollBar)window.FindName("DisplayHistoryScrollBar");
            scroll.Value = 4000;
            await WaitUntilAsync(() => pump.Latest?.Frames.FirstOrDefault()?.SessionSequence == 10_001);
            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            Assert.That(((CheckBox)window.FindName("PauseAutoScrollCheckBox")).IsChecked, Is.True);
            var historyRevision = pump.Latest!.Revision;
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(26_000, 1_000)
                .Select(i => CanDeviceFrame.CreateClassicDataFrame(0x321,
                    CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await WaitUntilAsync(() => pump.LastSequence == 27_000 && pump.Latest?.Revision > historyRevision);
            Assert.That(pump.Latest!.Frames[0].SessionSequence, Is.EqualTo(10_001));
            ((CheckBox)window.FindName("PauseAutoScrollCheckBox")).IsChecked = false;
            await WaitUntilAsync(() => pump.Latest?.Frames.LastOrDefault()?.SessionSequence == 27_000);
            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            ((TextBox)window.FindName("IdFilterTextBox")).Text = "FFFFFF";
            await WaitUntilAsync(() => pump.Latest?.TotalCount == 0);
            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            Assert.That(rows.Count, Is.Zero);
            ((TextBox)window.FindName("IdFilterTextBox")).Text = "";
            ((ComboBox)window.FindName("FrameViewModeBox")).SelectedIndex = 1;
            await WaitUntilAsync(() => pump.Latest?.Aggregates.Length == 1);
            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            Assert.That(((OnlineCanConsoleWindow.OnlineAggregateFrameRow)aggregates[0]!).Count,
                Is.EqualTo(27_000), "Aggregation must count frames while viewing the stream or browsing history.");
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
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
        var windowType = typeof(OnlineCanConsoleWindow);
        var sendButton = (Button)window.FindName("SendOnceButton");

        try
        {
            windowType
                .GetMethod("SendOnce_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, new object?[] { sendButton, new RoutedEventArgs() });
            await WaitUntilAsync(() => scenario.SendCallCount == 1);

            Assert.Multiple(() =>
            {
                Assert.That(
                    windowType.GetField("_sendOncePending", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(window),
                    Is.True);
                Assert.That(
                    windowType.GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(window),
                    Is.False,
                    "A single send must not put the whole console into its expensive global busy state.");
                Assert.That(sendButton.IsEnabled, Is.False);
            });

            await WaitUntilAsync(() =>
                windowType.GetField("_sendOncePending", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(window) is false);
            Assert.That(sendButton.IsEnabled, Is.True);
        }
        finally
        {
            window.AllowApplicationClose();
            window.Close();
        }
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
    public async Task UnverifiedPeriodicCapabilityKeepsPeriodicStartDisabledAfterUnlock()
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
                Assert.That(startPeriodic.IsEnabled, Is.False);
                Assert.That(startPeriodic.ToolTip?.ToString(), Does.Contain("尚未完成"));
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

    private static IList GetPrivateCollection(object instance, string fieldName) =>
        (IList)instance.GetType()
            .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(instance)!;

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }
}
