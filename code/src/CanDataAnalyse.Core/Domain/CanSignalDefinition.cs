namespace CanDataAnalyse.Core.Domain;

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
        IEnumerable<CanValueDescription> ValueDescriptions)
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
}
