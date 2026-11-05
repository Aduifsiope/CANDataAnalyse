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
    CanDeviceError? Error = null)
{
    public bool Succeeded => Outcome == BmsInjectionOutcome.Confirmed;
}

// This state belongs to the session/channel, not to a window, run or coordinator instance.
internal sealed class BmsInjectionChannelState
{
    private readonly object _gate = new();
    private bool _active;
    private byte _nextSequence;

    public bool TryBegin(out byte sequence)
    {
        lock (_gate)
        {
            sequence = _nextSequence;
            if (_active) return false;
            _active = true;
            _nextSequence = unchecked((byte)(_nextSequence + 1));
            return true;
        }
    }

    public void End()
    {
        lock (_gate) _active = false;
    }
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

    public ValueTask<BmsInjectionExecutionResult> SetAsync(ushort parameterId, decimal value,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.Set(parameterId, value, 0), cancellationToken);

    public ValueTask<BmsInjectionExecutionResult> SetRawAsync(ushort parameterId, ReadOnlySpan<byte> bytes,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.SetRaw(parameterId, bytes, 0), cancellationToken);

    public ValueTask<BmsInjectionExecutionResult> CancelAsync(ushort parameterId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(BmsInjectionRequest.Cancel(parameterId, 0), cancellationToken);

    private async ValueTask<BmsInjectionExecutionResult> ExecuteAsync(BmsInjectionRequest template,
        CancellationToken caller)
    {
        if (caller.IsCancellationRequested) return new(BmsInjectionOutcome.Canceled);
        if (GetUnavailableOutcome() is { } unavailable) return new(unavailable);
        if (!_state.TryBegin(out var sequence)) return new(BmsInjectionOutcome.Busy);

        var request = template.WithSequence(sequence);
        HostTimeSample? submission = null;
        BmsInjectionReply? reply = null;
        Task<CanSessionSendResult>? sending = null;
        TaskCompletionSource<HostTimeSample>? submitted = null;
        CancellationTokenSource? operation = null;
        try
        {
            operation = _transmitter.CreateInjectionCancellation(ChannelIndex, caller);
            var token = operation.Token;
            using var subscription = _session.Frames.Subscribe($"bms-injection-{Guid.NewGuid():N}",
                _subscriptionCapacity, OnlineFrameDeliveryClass.Complete,
                new OnlineCanFrameFilter(ChannelIndex, CanFrameDirection.Receive));
            submitted = new TaskCompletionSource<HostTimeSample>(TaskCreationOptions.RunContinuationsAsynchronously);
            var transport = new CanSendRequest(ChannelIndex, request.Frame, time => submitted.TrySetResult(time));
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

                if (timeout.IsCompleted)
                {
                    token.ThrowIfCancellationRequested();
                    // Drain already accepted ingress before deciding a deadline. UI/dispatcher delay
                    // must not turn an on-time adapter arrival into a late reply.
                    await _session.FlushIngressAsync(token).ConfigureAwait(false);
                    DrainReplies();
                    if (GetUnavailableOutcome() is { } lateFault) return new(lateFault, request, submission, reply);
                    if (subscription.RejectedCount > 0) return new(BmsInjectionOutcome.IntegrityLost, request, submission, reply);
                    if (reply is not null && sending.IsCompletedSuccessfully && sending.Result.Result.Succeeded)
                        return MatchedResult();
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
                await Task.WhenAny(readable, timeout, healthPoll,
                    sending.IsCompleted ? timeout : sending).ConfigureAwait(false);
            }

            void DrainReplies()
            {
                for (var count = 0; count < _subscriptionCapacity && subscription.Reader.TryRead(out var frame); count++)
                {
                    if (reply is not null || !BmsInjectionReplies.TryMatch(request, SessionId, ChannelIndex, frame, out var matched))
                        continue;
                    var age = ElapsedSeconds(submission, frame.HostMonotonicTicks);
                    if (age < 0 || age > (decimal)BmsInjectionRequest.ReplyTimeout.TotalSeconds ||
                        frame.HostCaptureSequence <= submission.CaptureSequence) continue;
                    reply = matched;
                }
            }

            BmsInjectionExecutionResult MatchedResult() => new(reply!.Succeeded
                ? BmsInjectionOutcome.Confirmed
                : reply.IsReservedResult ? BmsInjectionOutcome.ReservedResult : BmsInjectionOutcome.Rejected,
                request, submission, reply);
        }
        catch (OperationCanceledException)
        {
            await DrainSendAsync().ConfigureAwait(false);
            if (submitted?.Task.IsCompletedSuccessfully == true) submission ??= submitted.Task.Result;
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
                operation?.Dispose();
                _state.End();
            }
        }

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
