using System.Globalization;
using System.IO;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record OnlineProtocolSource(Guid SessionId, Guid RecordingId, int ChannelIndex,
    string RecordingPath, string AdapterType, string DeviceInstanceId);

internal sealed class OnlineProtocolFrameAdapter
{
    private readonly OnlineProtocolSource source;
    private readonly OnlineAscV1TimestampCapability capability;
    private (string Domain, long Epoch, ulong Zero)? timeline;
    private decimal? lastSeconds;
    private long lastSequence;
    private string? failureCode;

    internal OnlineProtocolFrameAdapter(OnlineProtocolSource source, OnlineAscV1TimestampCapability capability)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(capability);
        if (source.SessionId == Guid.Empty || source.RecordingId == Guid.Empty || source.ChannelIndex < 0 ||
            string.IsNullOrWhiteSpace(source.AdapterType) || string.IsNullOrWhiteSpace(source.DeviceInstanceId))
            throw new ArgumentException("Invalid online test source.", nameof(source));
        if (!capability.ReceiveTimestampAvailable || capability.Scope == CanDeviceTimestampScope.None)
            throw new ProtocolInputException("ONLINE_TIME_SOURCE_UNAVAILABLE");
        this.source = source with { RecordingPath = Path.GetFullPath(source.RecordingPath) };
        this.capability = capability;
    }

    // Called by one background consumer. Ignored channels and Tx never establish or advance this timeline.
    internal LogRecordEvent? Adapt(OnlineCanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (failureCode is not null) throw new InvalidOperationException("ONLINE_SOURCE_INTERRUPTED: " + failureCode);
        if (frame.ChannelIndex != source.ChannelIndex || frame.Direction != CanFrameDirection.Receive) return null;
        var position = new LogRecordSource(source.RecordingPath, frame.SessionSequence, 0, 0, "")
        {
            Online = new(source.RecordingId, frame.SessionId, frame.AdapterType, frame.DeviceInstanceId,
                frame.SessionSequence, frame.ChannelIndex, frame.Direction, frame.DeviceTimeDomainId,
                frame.DeviceTimeEpoch, frame.DeviceTimestampRaw, frame.DeviceTimeZeroRaw, frame.DeviceTimeWrapCount,
                capability.TickDurationNumerator, capability.TickDurationDenominator, capability.CounterBitWidth,
                capability.CounterModulus)
        };
        try
        {
            if (frame.SessionId != source.SessionId || frame.AdapterType != source.AdapterType || frame.DeviceInstanceId != source.DeviceInstanceId)
                throw new ProtocolInputException("ONLINE_SOURCE_CHANGED");
            if (frame.SessionSequence <= lastSequence) throw new ProtocolInputException("ONLINE_SEQUENCE_INVALID");
            if (string.IsNullOrWhiteSpace(frame.DeviceTimeDomainId)) throw new ProtocolInputException("ONLINE_TIME_DOMAIN_MISSING");
            var seconds = OnlineCanDeviceTime.ExactSeconds(frame, capability, "ONLINE");
            var identity = (frame.DeviceTimeDomainId!, frame.DeviceTimeEpoch, frame.DeviceTimeZeroRaw!.Value);
            if (timeline is { } established && established != identity) throw new ProtocolInputException("ONLINE_TIMELINE_CHANGED");
            if (lastSeconds is { } previous && seconds < previous) throw new ProtocolInputException("ONLINE_TIME_REGRESSION");
            var kind = frame.Frame.Kind switch
            {
                CanFrameKind.Data => IncrementalLogLineParseKind.DataFrame,
                CanFrameKind.Remote => IncrementalLogLineParseKind.RemoteFrame,
                _ => throw new ProtocolInputException("ONLINE_FRAME_KIND_UNSUPPORTED")
            };
            timeline = identity; lastSeconds = seconds; lastSequence = frame.SessionSequence;
            return new(position, kind, frame.Frame, seconds, seconds.ToString(CultureInfo.InvariantCulture), null);
        }
        catch (ProtocolInputException error)
        {
            failureCode = error.Code;
            throw new ProtocolInputException(error.Code, new(position.FilePath, position.RecordNumber, 0, 0)
                { Online = position.Online }, innerException: error);
        }
    }
}
