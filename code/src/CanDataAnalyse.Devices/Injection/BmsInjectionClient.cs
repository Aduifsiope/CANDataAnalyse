using System.Threading.Channels;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionOutcome
{
    Confirmed,
    Rejected,
    ReservedResult,
    SendFailed,
    TimedOut,
    Canceled,
    Busy,
    ChannelUnavailable,
    IntegrityLost,
    InternalError
}

public sealed record BmsInjectionExecutionResult(
    BmsInjectionOutcome Outcome,
    BmsInjectionRequest? Request = null,
    HostTimeSample? SubmissionTime = null,
    BmsInjectionReply? Reply = null,
    CanDeviceError? Error = null,
    CanOperationResult? SendResult = null)
{
    public bool Succeeded => Outcome == BmsInjectionOutcome.Confirmed;
    public bool InjectionConfirmed => Reply?.Succeeded == true && SubmissionTime is not null;
}

public sealed class BmsInjectionClient
{
    private static readonly TimeSpan HealthPollInterval = TimeSpan.FromMilliseconds(25);
    private readonly OnlineCanSession _session;
    private readonly OnlineCanTransmitCoordinator _transmitter;
    private readonly BmsInjectionChannelState _state;
    private readonly TimeProvider _timeProvider;
    private readonly int _subscriptionCapacity;

    internal BmsInjectionClient(OnlineCanSession session, OnlineCanTransmitCoordinator transmitter,
        int channelIndex, TimeProvider timeProvider, int subscriptionCapacity = 4096)
    {
        _session = session;
        _transmitter = transmitter;
        ChannelIndex = channelIndex;
        _state = session.GetInjectionState(channelIndex);
        _timeProvider = timeProvider;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(subscriptionCapacity);
        _subscriptionCapacity = subscriptionCapacity;
    }

    public int ChannelIndex { get; }
    public Guid SessionId => _session.SessionId;
    public bool IsRunReserved => !_state.IsAuthorized(null);

    internal CancellationTokenSource ObserveTransmissionLifetime() =>
        _transmitter.CreateInjectionCancellation(ChannelIndex, CancellationToken.None);

    internal bool TransmissionBlocked => _transmitter.IsInjectionTransmissionBlocked(ChannelIndex);

    internal BmsInjectionRunLease? TryAcquireRun()
    {
        if (GetUnavailableOutcome() is not null) return null;
        var configuration = _session.GetSnapshot().Channels[ChannelIndex].Configuration;
        return configuration?.Protocol == CanProtocolType.ClassicCan &&
            configuration.Mode == CanDataAnalyse.Devices.Capabilities.CanChannelMode.Normal
            ? _state.TryReserve() : null;
    }

    internal ValueTask<BmsInjectionExecutionResult> ExecuteOwnedAsync(BmsInjectionRequest request,
        BmsInjectionRunLease lease, CancellationToken cancellationToken = default,
        Action<BmsInjectionExecutionResult>? onConfirmation = null, Func<HostTimeSample?>? getStopBoundary = null) =>
        ReferenceEquals(lease.State, _state) ? ExecuteAsync(request, cancellationToken, lease.Id, onConfirmation, getStopBoundary) :
            ValueTask.FromResult(new BmsInjectionExecutionResult(BmsInjectionOutcome.Busy));

    public ValueTask<BmsInjectionExecutionResult> SetAsync(ushort parameterId, decimal value,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.Set(parameterId, value, 0), cancellationToken);

    public ValueTask<BmsInjectionExecutionResult> SetRawAsync(ushort parameterId, ReadOnlySpan<byte> bytes,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.SetRaw(parameterId, bytes, 0), cancellationToken);

    public ValueTask<BmsInjectionExecutionResult> CancelAsync(ushort parameterId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.Cancel(parameterId, 0), cancellationToken);

    public ValueTask<BmsInjectionExecutionResult> ClearAllAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.ClearAll(0), cancellationToken);

    public ValueTask<BmsInjectionExecutionResult> SetAllCellVoltagesAsync(decimal volts, CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.SetAllCellVoltages(volts, 0), cancellationToken);

    private async ValueTask<BmsInjectionExecutionResult> ExecuteAsync(BmsInjectionRequest template,
        CancellationToken caller, Guid? owner = null, Action<BmsInjectionExecutionResult>? onConfirmation = null,
        Func<HostTimeSample?>? getStopBoundary = null)
    {
        if (template.Operation == BmsInjectionOperation.Set && template.Parameter.Kind == BmsInjectionValueKind.RawBytes && template.RawValue > 1)
            throw new ArgumentOutOfRangeException(nameof(template), "External signals only accept 0 or 1.");
        if (caller.IsCancellationRequested) return new(BmsInjectionOutcome.Canceled);
        if (GetUnavailableOutcome() is { } unavailable) return new(unavailable);
        if (!_state.TryBegin(out var sequence, owner)) return new(BmsInjectionOutcome.Busy);

        var request = template.WithSequence(sequence);
        HostTimeSample? submission = null;
        BmsInjectionReply? reply = null;
        Task<CanSessionSendResult>? sending = null;
        TaskCompletionSource<HostTimeSample>? submitted = null;
        CancellationTokenSource? operation = null;
        OnlineCanFrameSubscription? subscription = null;
        HostTimeSample? canceledAt = null;
        var confirmationPublished = false;
        var result = await RunAsync().ConfigureAwait(false);
        return result with { SendResult = sending?.IsCompletedSuccessfully == true ? sending.Result.Result : null };

        async Task<BmsInjectionExecutionResult> RunAsync()
        {
            try
            {
                operation = _transmitter.CreateInjectionCancellation(ChannelIndex, caller);
                var token = operation.Token;
                using var boundary = token.Register(() => Interlocked.CompareExchange(ref canceledAt, _session.HostClock.Capture(), null));
                subscription = _session.Frames.Subscribe($"bms-injection-{Guid.NewGuid():N}",
                    _subscriptionCapacity, OnlineFrameDeliveryClass.Complete,
                    new OnlineCanFrameFilter(ChannelIndex, CanFrameDirection.Receive));
                submitted = new TaskCompletionSource<HostTimeSample>(TaskCreationOptions.RunContinuationsAsynchronously);
                var transport = new CanSendRequest(ChannelIndex, request.Frame, time => submitted.TrySetResult(time)) { InjectionOwner = owner };
                sending = _transmitter.SendInjectionAsync(transport, token);

                // Register and subscribe before sending: an Rx reply may precede SDK return/Tx publication.
                await Task.WhenAny(submitted.Task, sending).WaitAsync(token).ConfigureAwait(false);
                if (!submitted.Task.IsCompletedSuccessfully)
                {
                    var notSubmitted = await sending.ConfigureAwait(false);
                    if (notSubmitted.Result.Succeeded)
                        return new(BmsInjectionOutcome.InternalError, request, Error: new CanDeviceError(
                            CanDeviceErrorCode.InternalError, "INJECTION_SUBMISSION_TIME_MISSING",
                            "The adapter did not report the SDK submission boundary.", false));
                    return new(notSubmitted.Result.Error?.Code == CanDeviceErrorCode.Canceled
                        ? BmsInjectionOutcome.Canceled : BmsInjectionOutcome.SendFailed,
                        request, Error: notSubmitted.Result.Error);
                }
                submission = submitted.Task.Result;
                var elapsed = ElapsedSeconds(submission, _session.HostClock.Capture().MonotonicTicks);
                var remainingSeconds = Math.Clamp((decimal)BmsInjectionRequest.ReplyTimeout.TotalSeconds - elapsed, 0m, 1m);
                var timeout = Task.Delay(TimeSpan.FromSeconds((double)remainingSeconds), _timeProvider, token);
                Task<bool>? readable = null;
                var healthPoll = Task.Delay(HealthPollInterval, _timeProvider, token);

                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    DrainReplies();
                    PublishConfirmation();
                    if (GetUnavailableOutcome() is { } fault) return new(fault, request, submission, reply);
                    if (subscription.RejectedCount > 0) return new(BmsInjectionOutcome.IntegrityLost, request, submission, reply);

                    if (sending.IsCompleted)
                    {
                        var sent = await sending.ConfigureAwait(false);
                        if (!sent.Result.Succeeded)
                            return new(sent.Result.Error?.Code == CanDeviceErrorCode.Canceled
                                ? BmsInjectionOutcome.Canceled : BmsInjectionOutcome.SendFailed,
                                request, submission, reply, sent.Result.Error);
                        if (reply is not null) return MatchedResult();
                    }

                    if (reply is null && timeout.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        // Drain already accepted ingress before deciding a deadline. UI/dispatcher delay
                        // must not turn an on-time adapter arrival into a late reply.
                        await _session.FlushIngressAsync(token).ConfigureAwait(false);
                        DrainReplies();
                        PublishConfirmation();
                        if (GetUnavailableOutcome() is { } lateFault) return new(lateFault, request, submission, reply);
                        if (subscription.RejectedCount > 0) return new(BmsInjectionOutcome.IntegrityLost, request, submission, reply);
                        if (reply is not null) continue;
                        return new(BmsInjectionOutcome.TimedOut, request, submission, reply);
                    }

                    readable ??= subscription.Reader.WaitToReadAsync(token).AsTask();
                    if (readable.IsCompleted)
                    {
                        if (!await readable.ConfigureAwait(false))
                            return new(BmsInjectionOutcome.ChannelUnavailable, request, submission, reply);
                        readable = null;
                        continue;
                    }
                    if (healthPoll.IsCompleted) healthPoll = Task.Delay(HealthPollInterval, _timeProvider, token);
                    await Task.WhenAny(readable, reply is null ? timeout : healthPoll, healthPoll,
                        sending.IsCompleted ? healthPoll : sending).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                if (submitted?.Task.IsCompletedSuccessfully == true) submission ??= submitted.Task.Result;
                if (submission is not null && subscription is not null)
                {
                    try { await _session.FlushIngressAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception error) when (error is ObjectDisposedException or ChannelClosedException) { }
                    DrainReplies(); PublishConfirmation();
                }
                await DrainSendAsync().ConfigureAwait(false);
                return new(GetUnavailableOutcome() ?? BmsInjectionOutcome.Canceled, request, submission, reply);
            }
            catch (Exception exception) when (exception is ObjectDisposedException or ChannelClosedException)
            {
                return new(BmsInjectionOutcome.ChannelUnavailable, request, submission, reply);
            }
            catch (Exception exception)
            {
                return new(BmsInjectionOutcome.InternalError, request, submission, reply,
                    new CanDeviceError(CanDeviceErrorCode.InternalError, exception.GetType().Name, exception.Message, false));
            }
            finally
            {
                try
                {
                    if (operation is not null)
                    {
                        operation.Cancel();
                        // Do not release single-in-flight ownership while the SDK/queue is still unwinding.
                        await DrainSendAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    subscription?.Dispose();
                    operation?.Dispose();
                    _state.End();
                }
            }
        }

        void DrainReplies()
        {
            if (submission is null || subscription is null) return;
            for (var count = 0; count < _subscriptionCapacity && subscription.Reader.TryRead(out var frame); count++)
            {
                if (reply is not null || !BmsInjectionReplies.TryMatch(request, SessionId, ChannelIndex, frame, out var matched)) continue;
                var age = ElapsedSeconds(submission, frame.HostMonotonicTicks);
                var stop = getStopBoundary?.Invoke() ?? Volatile.Read(ref canceledAt);
                if (age < 0 || age > (decimal)BmsInjectionRequest.ReplyTimeout.TotalSeconds ||
                    frame.HostCaptureSequence <= submission.CaptureSequence ||
                    stop is not null && frame.HostCaptureSequence > stop.CaptureSequence) continue;
                reply = matched;
            }
        }

        void PublishConfirmation()
        {
            if (reply?.Succeeded != true || confirmationPublished) return;
            confirmationPublished = true;
            onConfirmation?.Invoke(MatchedResult());
        }

        BmsInjectionExecutionResult MatchedResult() => new(reply!.Succeeded
            ? BmsInjectionOutcome.Confirmed
            : reply.IsReservedResult ? BmsInjectionOutcome.ReservedResult : BmsInjectionOutcome.Rejected,
            request, submission, reply);

        async Task DrainSendAsync()
        {
            if (sending is null) return;
            try { await sending.ConfigureAwait(false); }
            catch (Exception)
            {
                // The execution path owns the terminal outcome. A concurrent coordinator disposal
                // may fault its send task; cleanup must not replace that outcome or retain ownership.
            }
        }
    }

    private BmsInjectionOutcome? GetUnavailableOutcome()
    {
        var snapshot = _session.GetSnapshot();
        if (snapshot.DeviceState != CanDeviceSessionState.Open ||
            snapshot.Channels[ChannelIndex].State != CanChannelState.Running)
            return BmsInjectionOutcome.ChannelUnavailable;
        return snapshot.Integrity != CanSessionIntegrity.Complete ? BmsInjectionOutcome.IntegrityLost : null;
    }

    private decimal ElapsedSeconds(HostTimeSample origin, long ticks) =>
        ((decimal)ticks - origin.MonotonicTicks) / _session.HostClock.MonotonicFrequency;
}
