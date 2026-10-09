using System.IO;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineCanWorkspaceServiceTests
{
    [Test]
    public async Task ListenOnlyAndFaultedChannelsRemainUnableToSendWithoutUnlockUi()
    {
        var scenario = new VirtualDeviceScenario("direct-send-safety", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(
            new CanChannelConfiguration(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.ListenOnly))).Succeeded, Is.True);
        var frame = CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [0x10]);
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Succeeded, Is.False);
        Assert.That(scenario.SendCallCount, Is.Zero);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(1))).Succeeded, Is.True);
        scenario.SetSendResult(1, CanOperationResult.Failure(CanDeviceErrorCode.InternalError, "driver fault"));
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(1, frame))).Succeeded, Is.False);
        var attempts = scenario.SendCallCount;
        scenario.SetSendResult(1, CanOperationResult.Success());
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(1, frame))).Succeeded, Is.False);
        Assert.That(scenario.SendCallCount, Is.EqualTo(attempts));
        Assert.That(workspace.ActiveSession!.GetSnapshot().Channels[1].State, Is.EqualTo(CanChannelState.Faulted));

        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(1))).Succeeded, Is.True);
        var recovered = workspace.ActiveSession.GetSnapshot();
        Assert.That(recovered.Channels[1].State, Is.EqualTo(CanChannelState.Running));
        Assert.That(recovered.Channels[1].IsTransmitUnlocked, Is.True);
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(1, frame))).Succeeded, Is.True);
        Assert.That(scenario.SendCallCount, Is.EqualTo(attempts + 1));
        Assert.That(recovered.Channels[0].State, Is.EqualTo(CanChannelState.Running));
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Succeeded, Is.False);
        Assert.That(scenario.SendCallCount, Is.EqualTo(attempts + 1));
    }

    [Test]
    public async Task OrdinarySendFailurePreservesDisplaySourceAndReceivesNewFrames()
    {
        var scenario = new VirtualDeviceScenario("ordinary-send-failure", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        var source = workspace.DisplaySource;
        Assert.That(source, Is.Not.Null);
        var pump = workspace.DisplayPump;
        var frame = CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [0x10]);
        scenario.SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed));
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Error?.Code,
            Is.EqualTo(CanDeviceErrorCode.SendFailed));
        Assert.That(workspace.DisplaySource, Is.EqualTo(source));
        Assert.That(workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        scenario.EnqueueReceiveBatch(0, [frame]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (pump.Latest?.RetainedCount != 1) await Task.Delay(5, timeout.Token);
        scenario.SetSendResult(0, CanOperationResult.Success());
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Succeeded, Is.True);
        Assert.That(workspace.DisplaySource, Is.EqualTo(source));
        Assert.That(scenario.StartCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task StartingNormalChannelsAllowsDirectSendButStopsStillBlockTransmission()
    {
        var scenario = new VirtualDeviceScenario("direct-send", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)],
            options: new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        var frame = CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [0x10]);
        foreach (var channel in new[] { 0, 1 })
        {
            Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(channel))).Succeeded, Is.True);
            Assert.That((await workspace.SendOnceAsync(new CanSendRequest(channel, frame))).Succeeded, Is.True);
        }
        Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        await workspace.StopAllSendingAsync();
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Succeeded, Is.False);
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(1, frame))).Succeeded, Is.False);
        Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        Assert.That((await workspace.StopChannelAsync(0)).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Succeeded, Is.True);
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(1, frame))).Succeeded, Is.False);
        Assert.That((await workspace.StopChannelAsync(0)).Succeeded, Is.True);
        Assert.That((await workspace.SendOnceAsync(new CanSendRequest(0, frame))).Succeeded, Is.False);
    }

    [Test]
    public async Task SharedPumpCreatedAfterChannelStartAutomaticallyUsesTheActiveSource()
    {
        var scenario = new VirtualDeviceScenario("late-display-pump", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        var pump = workspace.DisplayPump;
        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(0x120, CanFrameFormat.Standard, [0x10])]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (pump.Latest?.RetainedCount != 1) await Task.Delay(5, timeout.Token);
        Assert.That(pump.Model.Drain(-1, 10).RetainedFrameCount, Is.EqualTo(1));
        Assert.That(workspace.DisplayPump, Is.SameAs(pump));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TestRecordingLeaseRespectsOwnershipAndCannotStopReplacement(bool reuseManual)
    {
        var scenario = new VirtualDeviceScenario("recording-ownership", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        var directory = Path.Combine(Path.GetTempPath(), $"recording-ownership-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var options = new OnlineAscRecordingOptions(Path.Combine(directory, "first.asc"), MinimumFreeBytes: 0);
        try
        {
            if (reuseManual) Assert.That((await workspace.StartRecordingAsync(options)).Succeeded, Is.True);
            var runId = Guid.NewGuid();
            var acquired = await workspace.AcquireTestRecordingAsync(runId, options);
            Assert.That(acquired.Succeeded, Is.True, acquired.Result.Error?.DiagnosticMessage);
            var lease = acquired.Lease!;
            var recording = workspace.RecordingSnapshot!;
            Assert.That(lease.OwnsRecording, Is.EqualTo(!reuseManual));
            Assert.That(lease.RecordingId, Is.EqualTo(recording.RecordingId));
            Assert.That(recording.OwnerKind, Is.EqualTo(reuseManual
                ? OnlineRecordingOwnerKind.Manual : OnlineRecordingOwnerKind.ProtocolTest));
            Assert.That(recording.OwnerTestRunId, Is.EqualTo(reuseManual ? (Guid?)null : runId));
            if (!reuseManual)
            {
                Assert.That((await workspace.StopRecordingAsync(recording.RecordingId)).Succeeded, Is.False);
                Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.True);
                var other = await workspace.AcquireTestRecordingAsync(Guid.NewGuid(), options);
                Assert.That(other.Result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
                Assert.That(other.Lease, Is.Null);
                var repeated = await workspace.AcquireTestRecordingAsync(runId, options);
                Assert.That(repeated.Lease, Is.EqualTo(lease));
            }
            Assert.That((await workspace.ReleaseTestRecordingAsync(lease)).Succeeded, Is.True);
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(reuseManual));
            if (reuseManual)
                Assert.That((await workspace.StopRecordingAsync(recording.RecordingId)).Succeeded, Is.True);
            var metadata = OnlineAscStandardCodec.MetadataPath(recording.CurrentPath);
            using (var reader = File.OpenText(metadata))
            {
                var header = OnlineAscV1Codec.ReadHeader(reader);
                Assert.That(header.OwnerKind, Is.EqualTo(recording.OwnerKind));
                Assert.That(header.OwnerTestRunId, Is.EqualTo(recording.OwnerTestRunId));
            }
            Assert.That((await workspace.StartRecordingAsync(options with { Path = Path.Combine(directory, "replacement.asc") })).Succeeded, Is.True);
            var replacement = workspace.RecordingSnapshot!;
            var staleRelease = await workspace.ReleaseTestRecordingAsync(lease);
            Assert.That(staleRelease.Succeeded, Is.False);
            Assert.That(staleRelease.Snapshot, Is.Null);
            Assert.That((await workspace.StopRecordingAsync(recording.RecordingId)).Succeeded, Is.False);
            Assert.That(workspace.RecordingSnapshot!.RecordingId, Is.EqualTo(replacement.RecordingId));
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.True);
            Assert.That((await workspace.StopRecordingAsync(replacement.RecordingId)).Succeeded, Is.True);
        }
        finally
        {
            await workspace.ShutdownAsync();
            foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    [Test]
    public async Task ConcurrentTestRecordingAcquisitionHasOnlyOneOwnerAndCreationFailureHasNoLease()
    {
        var scenario = new VirtualDeviceScenario("concurrent-recording-owner", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        var directory = Path.Combine(Path.GetTempPath(), $"recording-owner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var options = new OnlineAscRecordingOptions(Path.Combine(directory, "first.asc"), MinimumFreeBytes: 0);
        try
        {
            Assert.ThrowsAsync<ArgumentException>(async () => await workspace.AcquireTestRecordingAsync(Guid.Empty, options));
            var failed = await workspace.AcquireTestRecordingAsync(Guid.NewGuid(), options with
                { Path = Path.Combine(directory, "missing", "recording.asc") });
            Assert.That(failed.Succeeded, Is.False);
            Assert.That(failed.Lease, Is.Null);
            Assert.That(workspace.RecordingSnapshot, Is.Null);
            var results = await Task.WhenAll(
                workspace.AcquireTestRecordingAsync(Guid.NewGuid(), options).AsTask(),
                workspace.AcquireTestRecordingAsync(Guid.NewGuid(), options with { Path = Path.Combine(directory, "second.asc") }).AsTask());
            Assert.That(results.Count(result => result.Succeeded), Is.EqualTo(1));
            Assert.That(results.Single(result => !result.Succeeded).Lease, Is.Null);
            Assert.That((await workspace.ReleaseTestRecordingAsync(results.Single(result => result.Succeeded).Lease!)).Succeeded, Is.True);
        }
        finally
        {
            await workspace.ShutdownAsync();
            foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    [Test]
    public async Task RecordingFileCreationFailureEntersSessionDiagnosticsWithoutStoppingChannel()
    {
        var scenario = new VirtualDeviceScenario("recording-io-failure", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        var missingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "capture.asc");
        var result = await workspace.StartRecordingAsync(new OnlineAscRecordingOptions(missingDirectory, MinimumFreeBytes: 0));
        var snapshot = workspace.ActiveSession!.GetSnapshot();
        var diagnostic = snapshot.Diagnostics.Single(item => item.Code == CanSessionDiagnosticCode.RecordingFailed);
        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(diagnostic.RecordingId, Is.Not.Null);
            Assert.That(diagnostic.MissingRange, Does.Contain("Unknown"));
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
            Assert.That(snapshot.DeviceState, Is.EqualTo(CanDeviceSessionState.Open));
            Assert.That(snapshot.Channels[0].State, Is.EqualTo(CanChannelState.Running));
        });
    }

    [TestCase(0, false)]
    [TestCase(1, false)]
    [TestCase(1, true)]
    public async Task AsynchronousFaultClearsOnlyAnInvalidDisplaySource(int faultChannel, bool disconnected)
    {
        var scenario = new VirtualDeviceScenario("display-fault", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(1))).Succeeded, Is.True);
        var source = workspace.DisplaySource;
        var notification = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.StateChanged += (_, _) =>
        {
            if (workspace.ActiveSession!.GetSnapshot().Channels[faultChannel].State == CanChannelState.Faulted)
                notification.TrySetResult();
        };
        if (disconnected) scenario.Disconnect(faultChannel);
        else scenario.FaultChannel(faultChannel);
        await notification.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(workspace.DisplaySource, faultChannel == 0 || disconnected
            ? Is.Null : Is.EqualTo(source));
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task FailedStopClearsOnlyTheFaultedDisplaySource(int stoppedChannel)
    {
        var scenario = new VirtualDeviceScenario("stop-failed-display", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(1))).Succeeded, Is.True);
        var source = workspace.DisplaySource;
        var pump = workspace.DisplayPump;
        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(0x120, CanFrameFormat.Standard, [0x10])]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (pump.Model.Drain(-1, 10).RetainedFrameCount != 1) await Task.Delay(5, timeout.Token);
        scenario.SetStopResult(stoppedChannel, CanOperationResult.Failure(CanDeviceErrorCode.InternalError, "reset failed"));
        var stopped = await workspace.StopChannelAsync(stoppedChannel);
        Assert.That(stopped.Succeeded, Is.False);
        Assert.That(workspace.ActiveSession!.GetSnapshot().Channels[stoppedChannel].State, Is.EqualTo(CanChannelState.Faulted));
        Assert.That(workspace.DisplaySource, stoppedChannel == 0 ? Is.Null : Is.EqualTo(source));
        Assert.That(pump.Model.Drain(-1, 10).RetainedFrameCount, Is.EqualTo(stoppedChannel == 0 ? 0 : 1));
        scenario.SetStopResult(stoppedChannel, CanOperationResult.Success());
    }

    [Test]
    public async Task RecordingRetainsBothChannelsAfterDisplaySourceSwitchAndDisconnect()
    {
        var scenario = new VirtualDeviceScenario("record-both-channels", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(1))).Succeeded, Is.True);

        var path = Path.Combine(Path.GetTempPath(), $"workspace-asc-{Guid.NewGuid():N}.asc");
        var volume = Path.Combine(Path.GetDirectoryName(path)!,
            Path.GetFileNameWithoutExtension(path) + ".part0001.asc");
        try
        {
            Assert.That((await workspace.StartRecordingAsync(new OnlineAscRecordingOptions(
                path, MinimumFreeBytes: 0, EnableTimeRotation: false))).Succeeded, Is.True);
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [0x10])]);
            Assert.That(workspace.SelectDisplayChannel(1), Is.True);
            scenario.EnqueueReceiveBatch(1, [CanDeviceFrame.CreateClassicDataFrame(
                0x121, CanFrameFormat.Standard, [0x11])]);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while ((workspace.RecordingSnapshot?.FrameCount ?? 0) < 2)
                await Task.Delay(5, timeout.Token);
            Assert.That((await workspace.DisconnectAsync()).Succeeded, Is.True);
            var result = workspace.RecordingSnapshot;
            var frames = OnlineAscStandardCodec.ReadVolume(volume).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(result?.IsRecording, Is.False);
                Assert.That(result?.IsComplete, Is.True);
                Assert.That(frames.Select(frame => frame.Frame.Id),
                    Is.EquivalentTo(new uint[] { 0x120, 0x121 }));
                Assert.That(frames.Select(frame => frame.ChannelIndex),
                    Is.EquivalentTo(new[] { 0, 1 }));
            });
        }
        finally
        {
            if (File.Exists(volume)) File.Delete(volume);
            File.Delete(OnlineAscStandardCodec.MetadataPath(volume));
        }
    }

    [Test]
    public async Task DeviceDisconnectClosesRecordingAsIncompleteWithoutHidingSessionFault()
    {
        var scenario = new VirtualDeviceScenario("faulted-recording", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);

        var path = Path.Combine(Path.GetTempPath(), $"faulted-asc-{Guid.NewGuid():N}.asc");
        var volume = Path.Combine(Path.GetDirectoryName(path)!,
            Path.GetFileNameWithoutExtension(path) + ".part0001.asc");
        try
        {
            Assert.That((await workspace.StartRecordingAsync(new OnlineAscRecordingOptions(
                path, MinimumFreeBytes: 0, EnableTimeRotation: false))).Succeeded, Is.True);
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [0x10])]);
            scenario.Disconnect(0);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (workspace.RecordingSnapshot?.IsRecording != false)
                await Task.Delay(5, timeout.Token);
            var recorded = workspace.RecordingSnapshot!;
            var session = workspace.ActiveSession!.GetSnapshot();
            var contents = File.ReadAllText(OnlineAscStandardCodec.MetadataPath(volume));
            Assert.Multiple(() =>
            {
                Assert.That(recorded.FrameCount, Is.EqualTo(1));
                Assert.That(recorded.IsComplete, Is.False);
                Assert.That(recorded.Diagnostic, Does.Contain("disconnected"));
                Assert.That(session.DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
                Assert.That(contents, Does.Contain("\"SessionSequence\":1"));
                Assert.That(contents, Does.Contain("\"Complete\":false"));
            });
        }
        finally
        {
            if (File.Exists(volume)) File.Delete(volume);
            File.Delete(OnlineAscStandardCodec.MetadataPath(volume));
        }
    }

    [Test]
    public async Task EmptyDisplayDrainDoesNotAllocateBatchBuffers()
    {
        var clock = new FakeHostClock();
        await using var composition = OnlineCanCompositionRoot.Create(new[] { CreateProvider(clock) }, clock);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        workspace.DrainDisplayFrames(4096);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) workspace.DrainDisplayFrames(4096);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Progress.WriteLine($"1,000 empty drains allocated {allocated:N0} bytes.");
        Assert.That(allocated, Is.LessThan(64_000));
    }

    [Test]
    public async Task SlowSynchronousDeviceScanReturnsControlToUiCallerImmediately()
    {
        var provider = new SlowSynchronousProvider(TimeSpan.FromMilliseconds(300));
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            new FakeHostClock(),
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var pending = composition.Workspace.EnumerateAsync().AsTask();
        var callElapsed = stopwatch.Elapsed;
        var devices = await pending;

        Assert.Multiple(() =>
        {
            Assert.That(callElapsed, Is.LessThan(TimeSpan.FromMilliseconds(100)));
            Assert.That(devices, Is.Empty);
        });
    }

    [Test]
    public async Task ConfiguringStartingAndStoppingChannelKeepsSafetyLockInSync()
    {
        var clock = new FakeHostClock();
        var provider = CreateProvider(clock);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        var connected = await composition.Workspace.ConnectAsync(device);

        var started = await composition.Workspace.ConfigureAndStartChannelAsync(
            Configuration(0));
        var unlocked = composition.Workspace.UnlockChannel(0);
        var stopped = await composition.Workspace.StopChannelAsync(0);
        var channel = connected.Session!.GetSnapshot().Channels[0];

        Assert.Multiple(() =>
        {
            Assert.That(started.Succeeded, Is.True);
            Assert.That(unlocked.Succeeded, Is.True);
            Assert.That(stopped.Succeeded, Is.True);
            Assert.That(channel.State, Is.EqualTo(CanChannelState.Configured));
            Assert.That(channel.IsTransmitUnlocked, Is.False);
            Assert.That(channel.Configuration, Is.EqualTo(Configuration(0)));
        });
    }

    [Test]
    public async Task DisplaySourceTracksOnlyOneRunningChannelWithoutStoppingTheOther()
    {
        var scenario = new VirtualDeviceScenario("display-selection", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create(
            [new VirtualCanDeviceProvider(scenario)]);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        var connected = await workspace.ConnectAsync(device);
        Assert.That(connected.Succeeded, Is.True);
        Assert.That(workspace.DisplaySource, Is.Null);

        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0))).Succeeded, Is.True);
        var first = workspace.DisplaySource;
        Assert.That(first, Is.Not.Null);
        Assert.That(first!.ChannelIndex, Is.Zero);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(1))).Succeeded, Is.True);
        Assert.That(workspace.DisplaySource, Is.EqualTo(first));

        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(
            0x321, CanFrameFormat.Standard, [1])]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (connected.Session!.LastAssignedSequence == 0)
            await Task.Delay(5, timeout.Token);

        Assert.That(workspace.SelectDisplayChannel(1), Is.True);
        var second = workspace.DisplaySource;
        Assert.Multiple(() =>
        {
            Assert.That(second?.ChannelIndex, Is.EqualTo(1));
            Assert.That(second?.StartAfterSequence, Is.GreaterThanOrEqualTo(1));
            Assert.That(workspace.SelectDisplayChannel(2), Is.False);
        });
        Assert.That((await workspace.StopChannelAsync(1)).Succeeded, Is.True);
        Assert.That(workspace.DisplaySource, Is.Null);
        Assert.That(connected.Session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        Assert.That(workspace.SelectedDisplayChannelIndex, Is.EqualTo(1));
    }

    [Test]
    public async Task DisplayDrainReceivesFramesWithoutOwningAdapterConnection()
    {
        var clock = new FakeHostClock();
        var scenario = new VirtualDeviceScenario(
            "online-workspace",
            CreateCapabilities(),
            clock: clock);
        var provider = new VirtualCanDeviceProvider(scenario);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        await composition.Workspace.ConnectAsync(device);
        await composition.Workspace.ConfigureAndStartChannelAsync(Configuration(0));
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x321,
                CanFrameFormat.Standard,
                new byte[] { 0x11, 0x22 }),
        });

        IReadOnlyList<OnlineCanFrame> frames = Array.Empty<OnlineCanFrame>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (frames.Count == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            frames = composition.Workspace.DrainDisplayFrames(10);
            await Task.Delay(5, timeout.Token);
        }

        Assert.Multiple(() =>
        {
            Assert.That(frames.Single().Frame.Id, Is.EqualTo(0x321));
            Assert.That(frames.Single().Frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
        });
    }

    [Test]
    public async Task DisplayAvailabilityWaitSurvivesConnectAndReconnectWithoutConsumingFrames()
    {
        var scenario = new VirtualDeviceScenario("display-wakeup", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create(new[] { new VirtualCanDeviceProvider(scenario) });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync(timeout.Token)).Single();
        var available = workspace.WaitForDisplayFramesAsync(timeout.Token).AsTask();
        Assert.That(available.IsCompleted, Is.False, "No busy polling while disconnected.");

        for (var connection = 0; connection < 2; connection++)
        {
            Assert.That((await workspace.ConnectAsync(device, timeout.Token)).Succeeded, Is.True);
            Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0), timeout.Token)).Succeeded, Is.True);
            Assert.That(available.IsCompleted, Is.False, "Connection changes are not frame arrivals.");
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(
                0x321, CanFrameFormat.Standard, [(byte)connection])]);
            await available;
            var frames = workspace.DrainDisplayFrames(10);
            Assert.That(frames.Single().Frame.Data, Is.EqualTo(new byte[] { (byte)connection }),
                "Waiting must not consume the frame that woke the display.");
            available = workspace.WaitForDisplayFramesAsync(timeout.Token).AsTask();
            Assert.That((await workspace.DisconnectAsync(timeout.Token)).Succeeded, Is.True);
            Assert.That(available.IsCompleted, Is.False);
        }

        timeout.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await available);
    }

    [Test]
    public async Task WaitingWithoutAConnectionCanBeCanceled()
    {
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        using var cancellation = new CancellationTokenSource();
        var available = composition.Workspace.WaitForDisplayFramesAsync(cancellation.Token).AsTask();
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await available.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    private static VirtualCanDeviceProvider CreateProvider(FakeHostClock clock) =>
        new(new VirtualDeviceScenario("online-workspace", CreateCapabilities(), clock: clock));

    private static CanDeviceCapabilities CreateCapabilities() =>
        new(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode>
            {
                CanChannelMode.Normal,
                CanChannelMode.ListenOnly,
                CanChannelMode.SelfReception,
            },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability());

    private static CanDeviceTimestampCapability CreateTimestampCapability() =>
        CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: true,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DeviceOpen);

    private static CanChannelConfiguration Configuration(int channelIndex) =>
        new(
            channelIndex,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal);

    private sealed class SlowSynchronousProvider : ICanDeviceProvider
    {
        private readonly TimeSpan _delay;

        public SlowSynchronousProvider(TimeSpan delay)
        {
            _delay = delay;
        }

        public CanAdapterDescriptor Adapter { get; } = new("slow", "Slow provider");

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
}
