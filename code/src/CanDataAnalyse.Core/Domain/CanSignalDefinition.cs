namespace CanDataAnalyse.Core.Domain;

public enum SignalValueKind
{
    Integer,
    Float32,
    Float64,
}

public enum CanSignalMultiplexRole
{
    None,
    Multiplexer,
    Multiplexed,
}

public readonly record struct CanSignalMultiplexRange(long Minimum, long Maximum)
{
    public bool Contains(long value) => value >= Minimum && value <= Maximum;
}

public sealed record CanSignalMultiplexing
{
    private static readonly CanSignalMultiplexing NoneValue =
        new(CanSignalMultiplexRole.None, null, []);

    private CanSignalMultiplexing(
        CanSignalMultiplexRole role,
        string? multiplexerSignalName,
        IEnumerable<CanSignalMultiplexRange> ranges)
    {
        var materializedRanges = ranges.ToArray();
        if (materializedRanges.Any(range => range.Minimum < 0 || range.Maximum < range.Minimum))
            throw new ArgumentOutOfRangeException(nameof(ranges));
        if (role == CanSignalMultiplexRole.Multiplexed &&
            (string.IsNullOrWhiteSpace(multiplexerSignalName) || materializedRanges.Length == 0))
            throw new ArgumentException("A multiplexed signal requires a selector and at least one range.");

        Role = role;
        MultiplexerSignalName = multiplexerSignalName;
        Ranges = Array.AsReadOnly(materializedRanges);
    }

    public CanSignalMultiplexRole Role { get; }

    public string? MultiplexerSignalName { get; }

    public IReadOnlyList<CanSignalMultiplexRange> Ranges { get; }

    public static CanSignalMultiplexing None => NoneValue;

    public static CanSignalMultiplexing Multiplexer() =>
        new(CanSignalMultiplexRole.Multiplexer, null, []);

    public static CanSignalMultiplexing Multiplexed(
        string multiplexerSignalName,
        IEnumerable<CanSignalMultiplexRange> ranges) =>
        new(CanSignalMultiplexRole.Multiplexed, multiplexerSignalName, ranges);

    public bool IsActive(long rawMultiplexerValue) =>
        Role != CanSignalMultiplexRole.Multiplexed ||
        Ranges.Any(range => range.Contains(rawMultiplexerValue));
}

public sealed record CanSignalDefinition
{
    public CanSignalDefinition(
        string Name,
        int StartBit,
        int Length,
        SignalByteOrder ByteOrder,
        bool IsSigned,
        double Factor,
        double Offset,
        double? Minimum,
        double? Maximum,
        string Unit,
        IEnumerable<string> Receivers,
        IEnumerable<CanValueDescription> ValueDescriptions,
        SignalValueKind ValueKind = SignalValueKind.Integer,
        CanSignalMultiplexing? Multiplexing = null)
    {
        ArgumentNullException.ThrowIfNull(Receivers);
        ArgumentNullException.ThrowIfNull(ValueDescriptions);

        this.Name = Name;
        this.StartBit = StartBit;
        this.Length = Length;
        this.ByteOrder = ByteOrder;
        this.IsSigned = IsSigned;
        this.Factor = Factor;
        this.Offset = Offset;
        this.Minimum = Minimum;
        this.Maximum = Maximum;
        this.Unit = Unit;
        this.Receivers = Receivers.ToArray();
        this.ValueDescriptions = ValueDescriptions.ToArray();
        this.ValueKind = ValueKind;
        this.Multiplexing = Multiplexing ?? CanSignalMultiplexing.None;
    }

    public string Name { get; }

    public int StartBit { get; }

    public int Length { get; }

    public SignalByteOrder ByteOrder { get; }

    public bool IsSigned { get; }

    public double Factor { get; }

    public double Offset { get; }

    public double? Minimum { get; }

    public double? Maximum { get; }

    public string Unit { get; }

    public IReadOnlyList<string> Receivers { get; }

    public IReadOnlyList<CanValueDescription> ValueDescriptions { get; }

    public SignalValueKind ValueKind { get; }

    public CanSignalMultiplexing Multiplexing { get; init; }
}
