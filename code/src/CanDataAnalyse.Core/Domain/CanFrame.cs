namespace CanDataAnalyse.Core.Domain;

public sealed record CanFrame
{
    private CanFrame(
        double timestampSeconds,
        uint id,
        CanFrameFormat format,
        CanFrameKind kind,
        IReadOnlyList<byte> data)
    {
        TimestampSeconds = timestampSeconds;
        Id = id;
        Format = format;
        Kind = kind;
        Data = data;
    }

    public double TimestampSeconds { get; }

    public uint Id { get; }

    public CanFrameFormat Format { get; }

    public CanFrameKind Kind { get; }

    public IReadOnlyList<byte> Data { get; }

    public int Dlc => Data.Count;

    public static CanFrame CreateDataFrame(double timestampSeconds, uint id, CanFrameFormat format, IReadOnlyList<byte> data)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "Classic CAN data length must be 0 to 8 bytes.");
        }

        return new CanFrame(timestampSeconds, id, format, CanFrameKind.Data, data.ToArray());
    }
}
