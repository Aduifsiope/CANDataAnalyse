using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Tests.Virtual;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionClientTests
{
    [TestCase(0, BmsInjectionOutcome.Confirmed)]
    [TestCase(1, BmsInjectionOutcome.Rejected)]
    [TestCase(2, BmsInjectionOutcome.Rejected)]
    [TestCase(3, BmsInjectionOutcome.Rejected)]
    [TestCase(4, BmsInjectionOutcome.Rejected)]
    [TestCase(5, BmsInjectionOutcome.Rejected)]
    [TestCase(6, BmsInjectionOutcome.Rejected)]
    [TestCase(7, BmsInjectionOutcome.Rejected)]
    [TestCase(128, BmsInjectionOutcome.ReservedResult)]
    public async Task AllCellVoltagesUsesOneRequestAndOneMatchingReplyWithoutFallback(byte code, BmsInjectionOutcome outcome)
    {
        await using var rig = await Rig.OpenAsync(); rig.AutoReply(code);
        var result = await rig.Transmitter.GetBmsInjectionClient(0).SetAllCellVoltagesAsync(3.7m);
        Assert.That(result.Outcome, Is.EqualTo(outcome));
        Assert.That(result.InjectionConfirmed, Is.EqualTo(code == 0));
        Assert.That(result.Request!.Frame.Data, Is.EqualTo(new byte[] { 0xFE, 0xFF, 0x74, 0x0E, 0, 0, 0, 0 }));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task AllCellVoltagesIgnoresPerCellAndMismatchedReplies()
    {
        await using var rig = await Rig.OpenAsync();
        rig.Scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            var replies = new List<CanDeviceFrame>();
            foreach (var index in new[] { 0, 1, 2, 3, 4, 5, 7 })
            {
                var wrong = bytes.ToArray(); wrong[index] ^= 1;
                replies.Add(CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, wrong));
            }
            var cell = bytes.ToArray(); cell[0] = 1; cell[1] = 1;
            replies.Add(CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, cell));
            replies.Add(CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes));
            rig.Scenario.EnqueueReceiveBatch(0, replies);
        };
        var result = await rig.Transmitter.GetBmsInjectionClient(0).SetAllCellVoltagesAsync(3.7m);
        Assert.That(result.Succeeded, Is.True); Assert.That(result.Reply!.Evidence.BatchIndex, Is.EqualTo(8));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task AllCellVoltagesTimeoutDoesNotSplitRetryOrCancel()
    {
        var time = new ManualInjectionTimeProvider(); await using var rig = await Rig.OpenAsync(time);
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAllCellVoltagesAsync(3.7m).AsTask();
        await time.WaitForDeadlineAsync(); time.Advance(TimeSpan.FromSeconds(1));
        Assert.That((await operation.WaitAsync(TimeSpan.FromSeconds(3))).Outcome, Is.EqualTo(BmsInjectionOutcome.TimedOut));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ReadOnlyReservationStatusTracksOwnershipWithoutAdmittingAManualSend()
    {
        await using var rig = await Rig.OpenAsync();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        Assert.That(client.IsRunReserved, Is.False);
        using (var lease = client.TryAcquireRun())
        {
            Assert.That(lease, Is.Not.Null);
            Assert.That(client.IsRunReserved, Is.True);
            Assert.That(rig.Transmitter.GetBmsInjectionClient(1).IsRunReserved, Is.False);
            var attempt = await rig.Session.SendAsync(new(0, CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [1])));
            Assert.That(attempt.Error!.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
            Assert.That(rig.Scenario.SendCallCount, Is.Zero);
            Assert.That(client.IsRunReserved, Is.True, "Reading status must not acquire or release a lease.");
        }
        Assert.That(client.IsRunReserved, Is.False);
    }

    [Test]
    public async Task ClearAllIgnoresOtherCommandsAndMismatchedEchoes()
    {
        await using var rig = await Rig.OpenAsync();
        rig.Scenario.SendSubmitted = (send, _) =>
        {
            var matching = send.Frame.Data.ToArray(); matching[6] = 0;
            var replies = new List<CanDeviceFrame> { Reply(0) };
            foreach (var index in new[] { 0, 1, 2, 3, 4, 5, 7 })
            {
                var wrong = matching.ToArray(); wrong[index] ^= 1;
                replies.Add(CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, wrong));
            }
            replies.Add(CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, matching));
            rig.Scenario.EnqueueReceiveBatch(0, replies);
        };
        var result = await rig.Transmitter.GetBmsInjectionClient(0).ClearAllAsync();
        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.Reply!.Evidence.BatchIndex, Is.EqualTo(8));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ClearAllTimeoutDoesNotRetryOrSendParameterCancellations()
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        var operation = rig.Transmitter.GetBmsInjectionClient(0).ClearAllAsync().AsTask();
        await time.WaitForDeadlineAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.That((await operation.WaitAsync(TimeSpan.FromSeconds(3))).Outcome, Is.EqualTo(BmsInjectionOutcome.TimedOut));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [TestCase(0, BmsInjectionOutcome.Confirmed)]
    [TestCase(4, BmsInjectionOutcome.Rejected)]
    [TestCase(7, BmsInjectionOutcome.Rejected)]
    [TestCase(128, BmsInjectionOutcome.ReservedResult)]
    public async Task ClearAllIsOneMatchedTransactionWithoutRetries(byte replyCode, BmsInjectionOutcome outcome)
    {
        await using var rig = await Rig.OpenAsync();
        rig.AutoReply(replyCode);
        var result = await rig.Transmitter.GetBmsInjectionClient(0).CancelAsync(0xFFFF);
        Assert.That(result.Outcome, Is.EqualTo(outcome));
        Assert.That(result.InjectionConfirmed, Is.EqualTo(replyCode == 0));
        Assert.That(result.Request!.Frame.Data, Is.EqualTo(new byte[] { 255, 255, 0, 0, 0, 0, 1, 0 }));
        Assert.That(result.Reply!.Evidence.Frame.Data[6], Is.EqualTo(replyCode));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }
    [Test]
    public async Task RunOwnershipBlocksManualAndDirectSendsButNotAnotherChannel()
    {
        await using var rig = await Rig.OpenAsync();
        await rig.Session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(1));
        await rig.Session.StartChannelAsync(1);
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        using var lease = client.TryAcquireRun();
        Assert.That(lease, Is.Not.Null);
        Assert.That(client.TryAcquireRun(), Is.Null);
        Assert.That((await rig.Transmitter.GetBmsInjectionClient(1).ExecuteOwnedAsync(
            BmsInjectionRequest.Set(0x0101, 3.7m, 0), lease!)).Outcome, Is.EqualTo(BmsInjectionOutcome.Busy));
        Assert.That((await client.SetAsync(0x0101, 3.7m)).Outcome, Is.EqualTo(BmsInjectionOutcome.Busy));
        var request = new CanSendRequest(0, CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [0]));
        Assert.That((await rig.Transmitter.SendOnceAsync(request)).Error!.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
        Assert.That((await rig.Session.SendAsync(request)).Error!.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
        Assert.That((await rig.Session.SendAsync(new(1, request.Frame))).Succeeded, Is.True);
        rig.AutoReply();
        Assert.That((await client.ExecuteOwnedAsync(BmsInjectionRequest.Set(0x0101, 3.7m, 0), lease!)).Succeeded, Is.True);
        lease!.Dispose();
        Assert.That((await client.SetAsync(0x0101, 3.7m)).Succeeded, Is.True);
    }

    [Test]
    public async Task ADisposedRunCannotSendEvenAfterAnotherRunAcquiresTheChannel()
    {
        await using var rig = await Rig.OpenAsync();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        var old = client.TryAcquireRun()!; old.Dispose();
        using var current = client.TryAcquireRun();
        var result = await client.ExecuteOwnedAsync(BmsInjectionRequest.Cancel(0x0101, 0), old);
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.Busy));
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task DisposingOwnershipDuringSdkExecutionDoesNotReleaseTheChannelEarly()
    {
        await using var rig = await Rig.OpenAsync();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        var lease = client.TryAcquireRun()!;
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException(); };
        using var cancel = new CancellationTokenSource();
        var operation = client.ExecuteOwnedAsync(BmsInjectionRequest.Set(0x0101, 3.7m, 0), lease, cancel.Token).AsTask();
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            cancel.Cancel(); lease.Dispose();
            Assert.That(client.TryAcquireRun(), Is.Null);
            Assert.That((await client.SetAsync(0x0101, 3.7m)).Outcome, Is.EqualTo(BmsInjectionOutcome.Busy));
        }
        finally { release.Set(); }
        await operation.WaitAsync(TimeSpan.FromSeconds(3));
        using var next = client.TryAcquireRun();
        Assert.That(next, Is.Not.Null);
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task QueuedRawWorkPreventsReservationAcrossDifferentCoordinators()
    {
        await using var rig = await Rig.OpenAsync();
        await using var other = new OnlineCanTransmitCoordinator(rig.Session, null);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException(); };
        var request = new CanSendRequest(0, CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [0]));
        var first = rig.Transmitter.SendOnceAsync(request).AsTask();
        Task<CanOperationResult>? queued = null;
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            queued = other.SendOnceAsync(request).AsTask();
            Assert.That(other.GetBmsInjectionClient(0).TryAcquireRun(), Is.Null);
        }
        finally { release.Set(); }
        await first; await queued!;
        using var lease = rig.Transmitter.GetBmsInjectionClient(0).TryAcquireRun();
        Assert.That(lease, Is.Not.Null);
    }

    [Test]
    public async Task ListenOnlyChannelCannotBeReservedForAnInjectionRun()
    {
        await using var rig = await Rig.OpenAsync();
        await rig.Session.StopChannelAsync(0);
        await rig.Session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(0, CanDataAnalyse.Devices.Capabilities.CanChannelMode.ListenOnly));
        await rig.Session.StartChannelAsync(0);
        using var lease = rig.Transmitter.GetBmsInjectionClient(0).TryAcquireRun();
        Assert.That(lease, Is.Null);
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task SendsThroughTheSessionAndConfirmsFromAnIndependentRxSubscription()
    {
        await using var rig = await Rig.OpenAsync();
        using var business = rig.Session.Frames.Subscribe("business", 32, OnlineFrameDeliveryClass.Complete);
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        var operation = client.SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });

        var result = await operation.WaitAsync(TimeSpan.FromSeconds(3));
        var observed = new List<OnlineCanFrame>();
        while (business.Reader.TryRead(out var frame)) observed.Add(frame);

        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.Confirmed));
            Assert.That(result.Request!.Frame.Data, Is.EqualTo(new byte[] { 1, 1, 0x74, 0x0e, 0, 0, 0, 0 }));
            Assert.That(result.SubmissionTime, Is.Not.Null);
            Assert.That(result.Reply!.Evidence.Frame.Id, Is.EqualTo(BmsInjectionRequest.ReplyCanId));
            Assert.That(observed.Any(frame => frame.Direction == CanFrameDirection.Receive &&
                frame.Frame.Id == BmsInjectionRequest.ReplyCanId), Is.True);
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
        });
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(255)]
    public async Task DeviceRejectionAndReservedCodesNeverRetryOrCancelAutomatically(byte code)
    {
        await using var rig = await Rig.OpenAsync();
        rig.AutoReply(code);
        var result = await rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m);
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(code > 7 ? BmsInjectionOutcome.ReservedResult : BmsInjectionOutcome.Rejected));
            Assert.That(result.Reply!.ResultCode, Is.EqualTo(code));
            Assert.That(result.Succeeded, Is.False);
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(rig.Session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        });
    }

    [Test]
    public async Task HistoricalExternalEvidenceCannotBypassTheNewSendRange()
    {
        await using var rig = await Rig.OpenAsync();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        using var lease = client.TryAcquireRun();
        var recorded = BmsInjectionRequest.RestoreExternalEvidence(0x0301, uint.MaxValue, 0);
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await client.ExecuteOwnedAsync(recorded, lease!));
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task ExplicitCancelAndRawValuesUseTheSameConfirmedTransport()
    {
        await using var rig = await Rig.OpenAsync();
        rig.AutoReply();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        var cancel = await client.CancelAsync(0x0101);
        var raw = await client.SetRawAsync(0x0301, new byte[] { 1, 0, 0, 0 });
        Assert.Multiple(() =>
        {
            Assert.That(cancel.Succeeded, Is.True);
            Assert.That(cancel.Request!.Frame.Data, Is.EqualTo(new byte[] { 1, 1, 0, 0, 0, 0, 1, 0 }));
            Assert.That(cancel.Reply!.ResultCode, Is.Zero);
            Assert.That(raw.Succeeded, Is.True);
            Assert.That(raw.Request!.Frame.Data, Is.EqualTo(new byte[] { 1, 3, 1, 0, 0, 0, 0, 1 }));
        });
    }

    [Test]
    public async Task TimeoutUsesTheOriginalDeadlineAndDoesNotRetry()
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await time.WaitForDeadlineAsync();
        rig.Scenario.Clock.Advance(TimeSpan.FromMilliseconds(900));
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(99), Reply(1) });
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 2);
        time.Advance(TimeSpan.FromSeconds(1));
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.TimedOut));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [TestCase(9_999_999L, BmsInjectionOutcome.Confirmed)]
    [TestCase(10_000_000L, BmsInjectionOutcome.Confirmed)]
    [TestCase(10_000_001L, BmsInjectionOutcome.TimedOut)]
    public async Task AdapterArrivalUsesAClosedOneSecondInterval(long elapsedTicks, BmsInjectionOutcome expected)
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await time.WaitForDeadlineAsync();
        rig.Scenario.Clock.Advance(TimeSpan.FromTicks(elapsedTicks));
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 1);
        await rig.Session.FlushIngressAsync(CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(1));
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Outcome, Is.EqualTo(expected));
        if (result.Reply is not null)
            Assert.That(result.Reply.Evidence.HostMonotonicTicks - result.SubmissionTime!.MonotonicTicks, Is.EqualTo(elapsedTicks));
    }

    [Test]
    public async Task ReplyBeforeSdkReturnsIsRetainedWithoutRetimestamping()
    {
        await using var rig = await Rig.OpenAsync();
        rig.Scenario.SetSendDelay(0, TimeSpan.FromMilliseconds(100));
        rig.AutoReply();
        var result = await rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m);
        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Reply!.Evidence.HostMonotonicTicks, Is.EqualTo(result.SubmissionTime!.MonotonicTicks));
            Assert.That(result.Reply.Evidence.SessionSequence, Is.LessThan(rig.Session.LastAssignedSequence));
            Assert.That(result.Reply.Evidence.HostCaptureSequence, Is.GreaterThan(result.SubmissionTime.CaptureSequence));
        });
    }

    [Test]
    public async Task OnTimeReplyCannotBecomeATimeoutWhileTheSdkIsStillReturning()
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        using var release = new ManualResetEventSlim();
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Scenario.SendSubmitted = (_, _) =>
        {
            rig.Scenario.EnqueueReceiveBatch(0, [Reply(0)]); queued.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var pending = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        try
        {
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await time.WaitForDeadlineAsync();
            await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 1);
            await rig.Session.FlushIngressAsync(CancellationToken.None);
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(50);
            Assert.That(pending.IsCompleted, Is.False, "Keep single-in-flight ownership until the SDK unwinds.");
        }
        finally { release.Set(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.Confirmed));
        Assert.That(result.Reply!.Succeeded, Is.True);
        Assert.That(result.InjectionConfirmed, Is.True);
        Assert.That(result.SendResult?.Succeeded, Is.True);
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SdkFailureAfterAcknowledgmentRetainsBothIndependentFacts()
    {
        await using var rig = await Rig.OpenAsync();
        rig.Scenario.SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed));
        using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) =>
        {
            rig.Scenario.EnqueueReceiveBatch(0, [Reply(0)]);
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        using var lease = client.TryAcquireRun();
        var confirmed = new TaskCompletionSource<BmsInjectionExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = client.ExecuteOwnedAsync(BmsInjectionRequest.Set(0x0101, 3.7m, 0), lease!,
            onConfirmation: value => confirmed.TrySetResult(value)).AsTask();
        try
        {
            var acknowledgment = await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.That(acknowledgment.InjectionConfirmed, Is.True);
            Assert.That(acknowledgment.SendResult, Is.Null, "A received reply cannot invent an SDK return.");
            Assert.That(pending.IsCompleted, Is.False);
        }
        finally { release.Set(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.InjectionConfirmed, Is.True);
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.SendResult?.Error?.Code, Is.EqualTo(CanDeviceErrorCode.SendFailed));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ReplyOnlyReceivedAfterStopDoesNotCreateAConfirmation()
    {
        await using var rig = await Rig.OpenAsync();
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Scenario.SendSubmitted = (_, _) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var pending = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m, stop.Token).AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            stop.Cancel();
            rig.Scenario.EnqueueReceiveBatch(0, [Reply(0)]);
            await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 1);
            await rig.Session.FlushIngressAsync(CancellationToken.None);
        }
        finally { release.Set(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.Canceled));
        Assert.That(result.Reply, Is.Null);
        Assert.That(result.InjectionConfirmed, Is.False);
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task DeadlineAlsoCancelsAnAdapterSendThatHasNotReturned()
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        rig.Scenario.SetSendDelay(0, TimeSpan.FromMinutes(1));
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await time.WaitForDeadlineAsync();
        rig.Scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        time.Advance(TimeSpan.FromSeconds(1));
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.TimedOut));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task QueueWaitingDoesNotStartTheReplyTimeoutAndOldQueuedRepliesAreIgnored(bool advanceHostClock)
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (request, _) =>
        {
            if (request.Frame.Id != 0x123) return;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
        };
        var otherSend = rig.Transmitter.SendOnceAsync(new CanSendRequest(0,
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, new byte[] { 0 }))).AsTask();
        Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
        Task<BmsInjectionExecutionResult>? operation = null;
        try
        {
            operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
            rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
            await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 1);
            await rig.Session.FlushIngressAsync(CancellationToken.None);
            if (advanceHostClock) rig.Scenario.Clock.Advance(TimeSpan.FromSeconds(10));
            time.Advance(TimeSpan.FromSeconds(10));
            Assert.That(operation.IsCompleted, Is.False);
        }
        finally { release.Set(); }
        await otherSend;
        await time.WaitForDeadlineAsync();
        Assert.That(operation!.IsCompleted, Is.False);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
        Assert.That((await operation.WaitAsync(TimeSpan.FromSeconds(3))).Succeeded, Is.True);
    }

    [Test]
    public async Task SharedSessionStateRejectsConcurrentClientsAndDoesNotConsumeBusySequence()
    {
        await using var rig = await Rig.OpenAsync();
        await using var secondTransmitter = new OnlineCanTransmitCoordinator(rig.Session, null);
        var first = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        var secondClient = secondTransmitter.GetBmsInjectionClient(0);
        Assert.That((await secondClient.SetAsync(0x0101, 3.7m)).Outcome, Is.EqualTo(BmsInjectionOutcome.Busy));
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
        Assert.That((await first).Succeeded, Is.True);
        rig.AutoReply();
        Assert.That((await secondClient.SetAsync(0x0101, 3.7m)).Request!.Sequence, Is.EqualTo(1));
    }

    [Test]
    public async Task SequenceWrapsAcrossRunsWithoutResettingOrDuplicatingRequests()
    {
        await using var rig = await Rig.OpenAsync();
        rig.AutoReply();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        for (var i = 0; i <= 256; i++)
        {
            var result = await client.SetAsync(0x0101, 3.7m);
            Assert.That(result.Succeeded, Is.True, $"Request {i}");
            Assert.That(result.Request!.Sequence, Is.EqualTo(unchecked((byte)i)));
        }
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(257));
    }

    [Test]
    public async Task InvalidOrAlreadyCanceledCallsNeverSubmitOrConsumeSequence()
    {
        await using var rig = await Rig.OpenAsync();
        rig.AutoReply();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        Assert.Throws<ArgumentException>(() => client.SetAsync(0x0101, 3.7001m));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.That((await client.SetAsync(0x0101, 3.7m, canceled.Token)).Outcome, Is.EqualTo(BmsInjectionOutcome.Canceled));
        var result = await client.SetAsync(0x0101, 3.7m);
        Assert.That(result.Request!.Sequence, Is.Zero);
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SdkFailureIsNotAnInjectionConfirmation()
    {
        await using var rig = await Rig.OpenAsync();
        rig.Scenario.SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed));
        var result = await rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m);
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.SendFailed));
        Assert.That(result.Error!.Code, Is.EqualTo(CanDeviceErrorCode.SendFailed));
        Assert.That(result.Reply, Is.Null);
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [TestCase("caller", BmsInjectionOutcome.Canceled)]
    [TestCase("stop-all", BmsInjectionOutcome.Canceled)]
    [TestCase("lock", BmsInjectionOutcome.Canceled)]
    [TestCase("channel-stop", BmsInjectionOutcome.ChannelUnavailable)]
    [TestCase("disconnect", BmsInjectionOutcome.ChannelUnavailable)]
    [TestCase("fault", BmsInjectionOutcome.ChannelUnavailable)]
    [TestCase("close", BmsInjectionOutcome.ChannelUnavailable)]
    public async Task StopAndFaultWhileAwaitingReplyCannotReviveOrAutoCancel(string cause, BmsInjectionOutcome expected)
    {
        await using var rig = await Rig.OpenAsync();
        using var cancellation = new CancellationTokenSource();
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m, cancellation.Token).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        switch (cause)
        {
            case "caller": cancellation.Cancel(); break;
            case "stop-all": await rig.Transmitter.StopAllAsync(); break;
            case "lock": rig.Transmitter.LockChannel(0); break;
            case "channel-stop": await rig.Session.StopChannelAsync(0); break;
            case "disconnect": rig.Scenario.Disconnect(0); break;
            case "fault": rig.Scenario.FaultChannel(0); break;
            case "close": await rig.Session.CloseAsync(); break;
        }
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(3));
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
        if (cause == "caller") Assert.That(rig.Session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
    }

    [Test]
    public async Task KnownDeviceDropsPreventFalseConfirmation()
    {
        await using var rig = await Rig.OpenAsync();
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) }, knownDeviceDrops: 1);
        Assert.That((await operation.WaitAsync(TimeSpan.FromSeconds(3))).Outcome, Is.EqualTo(BmsInjectionOutcome.IntegrityLost));
    }

    [Test]
    public async Task FullSubscriptionOverflowIsAnIntegrityFaultNotASuccessOrTimeout()
    {
        var time = new ManualInjectionTimeProvider();
        await using var rig = await Rig.OpenAsync(time);
        time.BeforeDeadlineTimer = () =>
        {
            rig.Scenario.EnqueueReceiveBatch(0, Enumerable.Repeat(Reply(0), 8));
            if (!SpinWait.SpinUntil(() => rig.Session.GetSnapshot().TotalReceivedFrames == 8, TimeSpan.FromSeconds(3)))
                throw new TimeoutException();
            rig.Session.FlushIngressAsync(CancellationToken.None).GetAwaiter().GetResult();
        };
        var client = new BmsInjectionClient(rig.Session, rig.Transmitter, 0, time, subscriptionCapacity: 1);
        var result = await client.SetAsync(0x0101, 3.7m);
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.IntegrityLost));
        Assert.That(rig.Session.GetSnapshot().CompleteSubscriptionOverflows, Is.GreaterThan(0));
    }

    [Test]
    public async Task WrongChannelAndRawEchoDoNotCompleteTheRequest()
    {
        await using var rig = await Rig.OpenAsync();
        await rig.Session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(1));
        await rig.Session.StartChannelAsync(1);
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        var wrongValue = CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, new byte[] { 1, 1, 0x75, 0x0e, 0, 0, 0, 0 });
        rig.Scenario.EnqueueReceiveBatch(1, new[] { Reply(0) });
        rig.Scenario.EnqueueReceiveBatch(0, new[] { wrongValue });
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 2);
        await rig.Session.FlushIngressAsync(CancellationToken.None);
        Assert.That(operation.IsCompleted, Is.False);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
        Assert.That((await operation.WaitAsync(TimeSpan.FromSeconds(3))).Succeeded, Is.True);
    }

    [Test]
    public async Task DuplicateAndLateRepliesCannotCompleteTheNextRequest()
    {
        await using var rig = await Rig.OpenAsync();
        var client = rig.Transmitter.GetBmsInjectionClient(0);
        var first = client.SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0), Reply(0) });
        Assert.That((await first.WaitAsync(TimeSpan.FromSeconds(3))).Succeeded, Is.True);
        var second = client.SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 2);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0, 7) });
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalReceivedFrames == 3);
        await rig.Session.FlushIngressAsync(CancellationToken.None);
        Assert.That(second.IsCompleted, Is.False);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(1) });
        var result = await second.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.Request!.Sequence, Is.EqualTo(1));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(2));
    }

    [Test]
    public async Task CancelWhileQueuedDoesNotSubmitAfterTheQueueResumes()
    {
        await using var rig = await Rig.OpenAsync();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
        };
        var otherSend = rig.Transmitter.SendOnceAsync(new CanSendRequest(0,
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, new byte[] { 0 }))).AsTask();
        Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
        using var cancellation = new CancellationTokenSource();
        Task<BmsInjectionExecutionResult>? operation = null;
        try
        {
            operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m, cancellation.Token).AsTask();
            cancellation.Cancel();
        }
        finally { release.Set(); }
        await otherSend;
        Assert.That((await operation!.WaitAsync(TimeSpan.FromSeconds(3))).Outcome, Is.EqualTo(BmsInjectionOutcome.Canceled));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SeparateChannelsHaveIndependentRequestSequenceLifetimes()
    {
        await using var rig = await Rig.OpenAsync();
        await rig.Session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(1));
        await rig.Session.StartChannelAsync(1);
        rig.AutoReply();
        var first = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        var second = rig.Transmitter.GetBmsInjectionClient(1).SetAsync(0x0101, 3.7m).AsTask();
        var results = await Task.WhenAll(first, second);
        Assert.That(results.All(result => result.Succeeded && result.Request!.Sequence == 0), Is.True);
        Assert.That(results.Select(result => result.Reply!.Evidence.ChannelIndex), Is.EquivalentTo(new[] { 0, 1 }));
    }

    [Test]
    public async Task HostClockDiscontinuityDoesNotProduceAFalseConfirmation()
    {
        await using var rig = await Rig.OpenAsync();
        var operation = rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m).AsTask();
        await WaitUntilAsync(() => rig.Session.GetSnapshot().TotalTransmittedFrames == 1);
        rig.Scenario.Clock.MoveMonotonicTicks(-1);
        rig.Scenario.EnqueueReceiveBatch(0, new[] { Reply(0) });
        Assert.That((await operation.WaitAsync(TimeSpan.FromSeconds(3))).Outcome, Is.EqualTo(BmsInjectionOutcome.IntegrityLost));
    }

    [Test]
    public async Task CancellationAtSdkSubmissionRetainsTheActualSubmissionEvidence()
    {
        await using var rig = await Rig.OpenAsync();
        using var cancellation = new CancellationTokenSource();
        rig.Scenario.SendSubmitted = (_, _) => cancellation.Cancel();
        var result = await rig.Transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m, cancellation.Token);
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.Canceled));
        Assert.That(result.SubmissionTime, Is.Not.Null, "Cancellation cannot imply a request was never submitted.");
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task DisposedCoordinatorReturnsAnUnavailableResultWithoutKeepingTheSessionBusy()
    {
        await using var rig = await Rig.OpenAsync();
        var retiredClient = rig.Transmitter.GetBmsInjectionClient(0);
        await rig.Transmitter.DisposeAsync();
        Assert.That((await retiredClient.SetAsync(0x0101, 3.7m)).Outcome, Is.EqualTo(BmsInjectionOutcome.ChannelUnavailable));
        await using var replacement = new OnlineCanTransmitCoordinator(rig.Session, null);
        Assert.That(replacement.UnlockChannel(0).Succeeded, Is.True);
        rig.AutoReply();
        var result = await replacement.GetBmsInjectionClient(0).SetAsync(0x0101, 3.7m);
        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.Request!.Sequence, Is.EqualTo(1), "Replacing a coordinator does not reset the channel sequence.");
    }

    private static CanDeviceFrame Reply(byte sequence, byte result = 0) =>
        CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended,
            new byte[] { 1, 1, 0x74, 0x0e, 0, 0, result, sequence });

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(1, deadline.Token);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(VirtualDeviceScenario scenario, CanDeviceSessionManager manager,
            OnlineCanSession session, OnlineCanTransmitCoordinator transmitter)
        {
            Scenario = scenario; Manager = manager; Session = session; Transmitter = transmitter;
        }

        public VirtualDeviceScenario Scenario { get; }
        private CanDeviceSessionManager Manager { get; }
        public OnlineCanSession Session { get; }
        public OnlineCanTransmitCoordinator Transmitter { get; }

        public static async Task<Rig> OpenAsync(TimeProvider? timeProvider = null)
        {
            var scenario = VirtualCanDeviceProviderTests.CreateScenario();
            var manager = new CanDeviceSessionManager(new[] { new VirtualCanDeviceProvider(scenario) }, scenario.Clock);
            var device = (await manager.EnumerateAsync()).Single();
            var session = (await manager.OpenAsync(device)).Session!;
            Assert.That((await session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(0))).Succeeded, Is.True);
            Assert.That((await session.StartChannelAsync(0)).Succeeded, Is.True);
            return new(scenario, manager, session, new OnlineCanTransmitCoordinator(session, null, timeProvider));
        }

        public void AutoReply(byte result = 0) => Scenario.SendSubmitted = (request, _) =>
        {
            var bytes = request.Frame.Data.ToArray();
            bytes[6] = result;
            Scenario.EnqueueReceiveBatch(request.ChannelIndex, new[] {
                CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes) });
        };

        public async ValueTask DisposeAsync()
        {
            await Transmitter.DisposeAsync();
            await Manager.DisposeAsync();
        }
    }
}
