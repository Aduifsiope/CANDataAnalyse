using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using static CanDataAnalyse.App.Tests.Online.WorkbenchIntegrationTests;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("One-minute virtual CAN workbench resource check; never uses hardware.")]
[Category("WorkbenchSoak")]
public sealed class WorkbenchResourceSoakTests
{
    [Test]
    public void ReceivingRecordingDrawingAndSendingRemainBoundedAcrossRepeatedNavigation() => WorkbenchDevicePageTests.Run(async (app, main, workspace, scenario) =>
    {
        var root = NewDirectory();
        Click(main, "ProtocolTestButton"); var injection = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        using var stop = new CancellationTokenSource();
        Task? producer = null;
        Task? verification = null;
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(injection, root, false);
            await Import(main.AnalysisWorkspace, injection.Workspace.DbcPath!);
            Field<MainWorkspaceController>(main.AnalysisWorkspace, "_controller").Messages.Single().Signals.Single().IsSelected = true;
            workspace.DisplayPump.SetCapacity(10_000);
            main.AnalysisWorkspace.ApplyChartHistoryDuration(1);
            Click(main, "CurveWorkspaceButton"); Click(main, "OnlineChartButton");
            var session = workspace.ActiveSession!;
            Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(root, "soak.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
            var recording = workspace.RecordingSnapshot!.RecordingId;
            using var evidence = session.Frames.Subscribe("p5-sequence-verification", 65536, OnlineFrameDeliveryClass.Complete);
            var subscriptions = SubscriptionCount(session);
            var rx = 0;
            verification = Task.Run(async () =>
            {
                long sequence = 0;
                await foreach (var frame in evidence.Reader.ReadAllAsync(stop.Token))
                {
                    Assert.That(frame.SessionSequence, Is.GreaterThan(sequence)); sequence = frame.SessionSequence;
                    if (frame.Direction != CanFrameDirection.Receive) continue;
                    var expected = Interlocked.Increment(ref rx);
                    Assert.That(BitConverter.ToInt32(frame.Frame.Data.ToArray()), Is.EqualTo(expected), "Every numbered Rx must arrive once, in order.");
                }
            });
            producer = Task.Run(async () =>
            {
                for (var batch = 0; batch < 3000; batch++)
                {
                    scenario.EnqueueReceiveBatch(0, Enumerable.Range(batch * 200 + 1, 200).Select(i =>
                        CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, BitConverter.GetBytes(i)).WithDeviceTimestamp((uint)i)).ToArray());
                    await Task.Delay(20, stop.Token);
                }
            });
            Click(main, "OnlineCanButton");
            var device = (OnlineCanWorkspaceControl)main.FindName("OnlineDeviceWorkspace");
            var stationary = new List<double>(); var switching = new List<double>(); var recovery = new List<double>();
            var memory = new List<long>();
            var samples = new List<object>();
            var clock = Stopwatch.StartNew();
            var nextSwitch = 5_000L; var nextSend = 0L; var nextSample = 10_000L;
            var cycles = 0;
            while (!producer.IsCompleted)
            {
                var input = Stopwatch.StartNew(); await Task.Delay(10);
                (clock.ElapsedMilliseconds < 5_000 ? stationary : switching).Add(input.Elapsed.TotalMilliseconds);
                if (clock.ElapsedMilliseconds >= nextSend)
                {
                    if (clock.ElapsedMilliseconds < 5_000 || device.Visibility == Visibility.Visible)
                    {
                        var button = (Button)device.FindName("SendOnceButton");
                        if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    nextSend = clock.ElapsedMilliseconds + 100;
                }
                if (clock.ElapsedMilliseconds >= nextSwitch)
                {
                    var latency = Stopwatch.StartNew(); Cycle(main); recovery.Add(latency.Elapsed.TotalMilliseconds); cycles++;
                    if (latency.ElapsedMilliseconds > 1000) TestContext.Progress.WriteLine($"Slow navigation: {latency.ElapsedMilliseconds} ms at {clock.ElapsedMilliseconds} ms");
                    Assert.That(SubscriptionCount(session), Is.EqualTo(subscriptions));
                    Assert.That(Field<DispatcherTimer>(device, "_refreshTimer").IsEnabled, Is.False);
                    Assert.That(Field<DispatcherTimer>(injection, "timer").IsEnabled, Is.False);
                    Assert.That(Field<DispatcherTimer>(main.AnalysisWorkspace, "_onlineChartTimer").IsEnabled, Is.True);
                    Click(main, "OnlineCanButton");
                    var send = (Button)device.FindName("SendOnceButton");
                    if (send.IsEnabled) send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Click(main, "CurveWorkspaceButton");
                    nextSwitch = clock.ElapsedMilliseconds + 200;
                }
                if (clock.ElapsedMilliseconds >= nextSample)
                {
                    var managed = GC.GetTotalMemory(true); memory.Add(managed);
                    TestContext.Progress.WriteLine($"Resource sample: elapsed={clock.ElapsedMilliseconds} ms, cycles={cycles}, managed={managed / 1024 / 1024} MiB");
                    using var process = Process.GetCurrentProcess();
                    var model = workspace.DisplayPump.Model;
                    int retainedSamples;
                    lock (Field<object>(model, "_gate")) retainedSamples = Field<ICollection>(model, "_samples").Count;
                    var retainedFrames = workspace.DisplayPump.Latest?.RetainedCount ?? 0;
                    samples.Add(new { ElapsedMs = clock.ElapsedMilliseconds, ManagedBytes = managed,
                        WorkingSetBytes = process.WorkingSet64, Handles = process.HandleCount,
                        RetainedFrameCount = retainedFrames, RetainedSampleCount = retainedSamples, Subscribers = SubscriptionCount(session) });
                    Assert.That(retainedFrames, Is.LessThanOrEqualTo(10_000));
                    Assert.That(retainedSamples, Is.LessThanOrEqualTo(60_001));
                    Assert.That(app.Windows.Count, Is.EqualTo(1));
                    nextSample += 10_000;
                }
                if (verification.IsFaulted) await verification;
            }
            await producer;
            Click(main, "CurveWorkspaceButton");
            await Until(() => Volatile.Read(ref rx) == 600_000 && workspace.DisplayPump.LastSequence == session.LastAssignedSequence &&
                !Field<bool>(device, "_sendOncePending") && workspace.RecordingSnapshot!.FrameCount == 600_000 + scenario.SendCallCount);
            Assert.That((await workspace.StopRecordingAsync(recording)).Succeeded, Is.True);
            static double P95(List<double> values) => values.Order().ElementAt((int)((values.Count - 1) * .95));
            var report = new { DurationMs = clock.ElapsedMilliseconds, Received = rx, Sent = scenario.SendCallCount,
                Cycles = cycles, StationaryInputP95Ms = P95(stationary), SwitchingInputP95Ms = P95(switching),
                MaximumInputMs = switching.Max(), NavigationP95Ms = P95(recovery), ManagedGrowthBytes = memory[^1] - memory[0], Samples = samples };
            TestContext.WriteLine(JsonSerializer.Serialize(report));
            await File.WriteAllTextAsync(Path.Combine(OutputDirectory(), "resource-soak.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Assert.That(workspace.RecordingSnapshot!.IsComplete, Is.True);
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete), JsonSerializer.Serialize(session.GetSnapshot().Diagnostics));
            Assert.That(session.GetSnapshot().Channels.Sum(channel => channel.IngressQueueDepth), Is.Zero);
            Assert.That(workspace.DisplayPump.Failure, Is.Null);
            Assert.That(SubscriptionCount(session), Is.EqualTo(subscriptions - 1), "Only the stopped recorder subscription is removed.");
            Assert.That(scenario.ConfigureCallCount, Is.EqualTo(1)); Assert.That(scenario.StartCallCount, Is.EqualTo(1));
            Assert.That(scenario.SendCallCount, Is.GreaterThan(200));
            Assert.That(cycles, Is.GreaterThanOrEqualTo(100));
            await Until(() => LoggerPointCount(main) > 0);
            Assert.That(LoggerPointCount(main), Is.LessThanOrEqualTo(60_001));
            Assert.That(memory[^1] - memory[0], Is.LessThan(48L * 1024 * 1024), "Retained managed memory must plateau after the bounded chart history warms up.");
            Assert.That(switching.Max(), Is.LessThan(1000), "Page refresh must not block input for a second.");
        }
        finally
        {
            stop.Cancel();
            foreach (var task in new[] { producer, verification }) if (task is not null)
                try { await task; } catch (OperationCanceledException) { }
            if (workspace.RecordingSnapshot is { IsRecording: true } recording) await workspace.StopRecordingAsync(recording.RecordingId);
            await injection.DisposeAsync(); Directory.Delete(root, true);
        }
    }, TimeSpan.FromMinutes(3), sendTimestampAvailable: false);
}
