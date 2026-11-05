using System.Diagnostics.CodeAnalysis;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionResultCode : byte
{
    Success = 0,
    UnknownParameter = 1,
    UnsupportedParameter = 2,
    OutOfRange = 3,
    StateNotAllowed = 4,
    InvalidRequest = 5,
    Busy = 6,
    ExecutionFailed = 7
}

public sealed class BmsInjectionReply
{
    internal BmsInjectionReply(BmsInjectionRequest request, byte resultCode, OnlineCanFrame evidence)
    {
        Request = request; ResultCode = resultCode; Evidence = evidence;
    }

    public BmsInjectionRequest Request { get; }
    public byte ResultCode { get; }
    public bool Succeeded => ResultCode == 0;
    public bool IsReservedResult => ResultCode > 7;
    public BmsInjectionResultCode? KnownResult => IsReservedResult ? null : (BmsInjectionResultCode)ResultCode;
    public OnlineCanFrame Evidence { get; }
}

public static class BmsInjectionReplies
{
    public static bool TryMatch(BmsInjectionRequest request, Guid expectedSessionId, int expectedChannelIndex,
        OnlineCanFrame candidate, [NotNullWhen(true)] out BmsInjectionReply? reply)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);
        if (expectedSessionId == Guid.Empty) throw new ArgumentException("A session identity is required.", nameof(expectedSessionId));
        ArgumentOutOfRangeException.ThrowIfNegative(expectedChannelIndex);
        reply = null;
        var frame = candidate.Frame;
        if (candidate.SessionId != expectedSessionId || candidate.ChannelIndex != expectedChannelIndex ||
            candidate.Direction != CanFrameDirection.Receive || frame.Direction != CanFrameDirection.Receive ||
            frame.Channel != expectedChannelIndex || frame.Id != BmsInjectionRequest.ReplyCanId ||
            frame.Protocol != CanProtocolType.ClassicCan || frame.Format != CanFrameFormat.Extended ||
            frame.Kind != CanFrameKind.Data || frame.DlcCode != 8 || frame.Data.Count != 8)
            return false;

        var expected = request.Frame.Data;
        // B6 is the reply result code, not an echo of the request operation (notably for cancellation).
        for (var i = 0; i < 6; i++) if (frame.Data[i] != expected[i]) return false;
        if (frame.Data[7] != request.Sequence) return false;
        reply = new(request, frame.Data[6], candidate);
        return true;
    }
}
