namespace CanDataAnalyse.Core.Domain;

public sealed record CanMessageDefinition
{
    public CanMessageDefinition(
        uint Id,
        CanFrameFormat Format,
        string Name,
        int Dlc,
        string Transmitter,
        IEnumerable<CanSignalDefinition> Signals,
        CanMessageProtocolRule? ProtocolRule = null,
        CanMessageCycleTime? CycleTime = null)
    {
        ArgumentNullException.ThrowIfNull(Signals);

        this.Id = Id;
        this.Format = Format;
        this.Name = Name;
        this.Dlc = Dlc;
        this.Transmitter = Transmitter;
        this.Signals = Signals.ToArray();
        this.ProtocolRule = ProtocolRule ??
            CanMessageProtocolRule.InferFromPayloadLength(Dlc);
        this.CycleTime = CycleTime;
    }

    public uint Id { get; }

    public CanFrameFormat Format { get; }

    public string Name { get; }

    public int Dlc { get; }

    public string Transmitter { get; }

    public IReadOnlyList<CanSignalDefinition> Signals { get; }

    public CanMessageProtocolRule ProtocolRule { get; }

    public CanMessageCycleTime? CycleTime { get; }
}
