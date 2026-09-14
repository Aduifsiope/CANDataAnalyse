namespace CanDataAnalyse.Core.Domain;

public sealed record CanFrame
{
    private CanFrame(
        double timestampSeconds,
        uint id,
        CanFrameFormat format,
        CanFrameKind kind,
        IReadOnlyList<byte> data,
        CanProtocolType protocol,
        int? channel,
        CanFrameDirection direction,
        int dlcCode,
        bool bitRateSwitch,
        bool errorStateIndicator)
    {
        TimestampSeconds = timestampSeconds;
        Id = id;
        Format = format;
        Kind = kind;
        Data = data;
        Protocol = protocol;
        Channel = channel;
        Direction = direction;
        DlcCode = dlcCode;
        BitRateSwitch = bitRateSwitch;
        ErrorStateIndicator = errorStateIndicator;
    }

    public double TimestampSeconds { get; }

    public uint Id { get; }

    public CanFrameFormat Format { get; }

    public CanFrameKind Kind { get; }

    public IReadOnlyList<byte> Data { get; }

    public CanProtocolType Protocol { get; }

    public int? Channel { get; }

    public CanFrameDirection Direction { get; }

    public int DlcCode { get; }

    public int DataLength => Data.Count;

    public bool BitRateSwitch { get; }

    public bool ErrorStateIndicator { get; }

    public int Dlc => DataLength;

    public static CanFrame CreateDataFrame(double timestampSeconds, uint id, CanFrameFormat format, IReadOnlyList<byte> data)
        => CreateClassicDataFrame(timestampSeconds, id, format, data);

    public static CanFrame CreateClassicDataFrame(
        double timestampSeconds,
        uint id,
        CanFrameFormat format,
        IReadOnlyList<byte> data,
        int? channel = null,
        CanFrameDirection direction = CanFrameDirection.Unknown)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "Classic CAN data length must be 0 to 8 bytes.");
        }

        ValidateIdentity(id, format);
        return new CanFrame(
            timestampSeconds,
            id,
            format,
            CanFrameKind.Data,
            data.ToArray(),
            CanProtocolType.ClassicCan,
            channel,
            direction,
            data.Count,
            bitRateSwitch: false,
            errorStateIndicator: false);
    }

    public static CanFrame CreateClassicRemoteFrame(
        double timestampSeconds,
        uint id,
        CanFrameFormat format,
        int requestedDataLength,
        int? channel = null,
        CanFrameDirection direction = CanFrameDirection.Unknown)
    {
        if (requestedDataLength is < 0 or > 8)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestedDataLength),
                "Classic CAN remote data length must be 0 to 8 bytes.");
        }

        ValidateIdentity(id, format);
        return new CanFrame(
            timestampSeconds,
            id,
            format,
            CanFrameKind.Remote,
            Array.Empty<byte>(),
            CanProtocolType.ClassicCan,
            channel,
            direction,
            requestedDataLength,
            bitRateSwitch: false,
            errorStateIndicator: false);
    }

    public static CanFrame CreateCanFdDataFrame(
        double timestampSeconds,
        uint id,
        CanFrameFormat format,
        int dlcCode,
        IReadOnlyList<byte> data,
        int? channel = null,
        CanFrameDirection direction = CanFrameDirection.Unknown,
        bool bitRateSwitch = false,
        bool errorStateIndicator = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        ValidateIdentity(id, format);

        if (!CanDataLengthCode.TryGetDataLength(dlcCode, out var expectedLength) ||
            data.Count != expectedLength)
        {
            throw new ArgumentException(
                $"CAN FD DLC code {dlcCode} requires {expectedLength} data bytes, but received {data.Count}.",
                nameof(data));
        }

        return new CanFrame(
            timestampSeconds,
            id,
            format,
            CanFrameKind.Data,
            data.ToArray(),
            CanProtocolType.CanFd,
            channel,
            direction,
            dlcCode,
            bitRateSwitch,
            errorStateIndicator);
    }

    private static void ValidateIdentity(uint id, CanFrameFormat format)
    {
        if (id > 0x1FFFFFFF ||
            (format == CanFrameFormat.Standard && id > 0x7FF))
        {
            throw new ArgumentOutOfRangeException(nameof(id), "CAN ID does not match its frame format.");
        }
    }
}
