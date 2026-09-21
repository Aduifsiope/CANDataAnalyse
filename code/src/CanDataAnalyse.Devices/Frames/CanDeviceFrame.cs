using CanDataAnalyse.Core.Domain;
using System.Collections.ObjectModel;

namespace CanDataAnalyse.Devices.Frames;

public sealed class CanDeviceFrame
{
    private readonly byte[] _data;
    private readonly ReadOnlyCollection<byte> _readOnlyData;

    private CanDeviceFrame(
        uint id,
        CanFrameFormat format,
        CanFrameKind kind,
        CanProtocolType protocol,
        int dlcCode,
        IReadOnlyList<byte> data,
        bool bitRateSwitch,
        bool errorStateIndicator,
        ulong? deviceTimestampRaw)
    {
        Id = id;
        Format = format;
        Kind = kind;
        Protocol = protocol;
        DlcCode = dlcCode;
        _data = data.ToArray();
        _readOnlyData = Array.AsReadOnly(_data);
        BitRateSwitch = bitRateSwitch;
        ErrorStateIndicator = errorStateIndicator;
        DeviceTimestampRaw = deviceTimestampRaw;
    }

    public uint Id { get; }

    public CanFrameFormat Format { get; }

    public CanFrameKind Kind { get; }

    public CanProtocolType Protocol { get; }

    public int DlcCode { get; }

    public IReadOnlyList<byte> Data => _readOnlyData;

    public bool BitRateSwitch { get; }

    public bool ErrorStateIndicator { get; }

    public ulong? DeviceTimestampRaw { get; }

    public static CanDeviceFrame CreateCanFdDataFrame(
        uint id,
        CanFrameFormat format,
        int dlcCode,
        ReadOnlySpan<byte> data,
        bool bitRateSwitch = false,
        bool errorStateIndicator = false,
        ulong? deviceTimestampRaw = null)
    {
        var validated = CanFrame.CreateCanFdDataFrame(
            timestampSeconds: 0,
            id: id,
            format: format,
            dlcCode: dlcCode,
            data: data.ToArray(),
            bitRateSwitch: bitRateSwitch,
            errorStateIndicator: errorStateIndicator);

        return new CanDeviceFrame(
            validated.Id,
            validated.Format,
            validated.Kind,
            validated.Protocol,
            validated.DlcCode,
            validated.Data,
            validated.BitRateSwitch,
            validated.ErrorStateIndicator,
            deviceTimestampRaw);
    }

    public static CanDeviceFrame CreateClassicDataFrame(
        uint id,
        CanFrameFormat format,
        ReadOnlySpan<byte> data,
        ulong? deviceTimestampRaw = null)
    {
        var validated = CanFrame.CreateClassicDataFrame(
            timestampSeconds: 0,
            id: id,
            format: format,
            data: data.ToArray());

        return FromValidatedFrame(validated, deviceTimestampRaw);
    }

    public static CanDeviceFrame CreateClassicRemoteFrame(
        uint id,
        CanFrameFormat format,
        int requestedDataLength,
        ulong? deviceTimestampRaw = null)
    {
        var validated = CanFrame.CreateClassicRemoteFrame(
            timestampSeconds: 0,
            id: id,
            format: format,
            requestedDataLength: requestedDataLength);

        return FromValidatedFrame(validated, deviceTimestampRaw);
    }

    public CanFrame ToCoreFrame(
        double timestampSeconds,
        int? channelIndex,
        CanFrameDirection direction)
    {
        return Protocol switch
        {
            CanProtocolType.ClassicCan when Kind == CanFrameKind.Remote =>
                CanFrame.CreateClassicRemoteFrame(
                    timestampSeconds: timestampSeconds,
                    id: Id,
                    format: Format,
                    requestedDataLength: DlcCode,
                    channel: channelIndex,
                    direction: direction),
            CanProtocolType.CanFd => CanFrame.CreateCanFdDataFrame(
                timestampSeconds: timestampSeconds,
                id: Id,
                format: Format,
                dlcCode: DlcCode,
                data: _data,
                channel: channelIndex,
                direction: direction,
                bitRateSwitch: BitRateSwitch,
                errorStateIndicator: ErrorStateIndicator),
            CanProtocolType.ClassicCan => CanFrame.CreateClassicDataFrame(
                timestampSeconds: timestampSeconds,
                id: Id,
                format: Format,
                data: _data,
                channel: channelIndex,
                direction: direction),
            _ => throw new InvalidOperationException($"Unsupported CAN protocol: {Protocol}."),
        };
    }

    public CanDeviceFrame WithDeviceTimestamp(ulong? deviceTimestampRaw) =>
        new(
            Id,
            Format,
            Kind,
            Protocol,
            DlcCode,
            _data,
            BitRateSwitch,
            ErrorStateIndicator,
            deviceTimestampRaw);

    private static CanDeviceFrame FromValidatedFrame(
        CanFrame frame,
        ulong? deviceTimestampRaw)
    {
        return new CanDeviceFrame(
            frame.Id,
            frame.Format,
            frame.Kind,
            frame.Protocol,
            frame.DlcCode,
            frame.Data,
            frame.BitRateSwitch,
            frame.ErrorStateIndicator,
            deviceTimestampRaw);
    }
}
