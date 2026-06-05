namespace CanDataAnalyse.Core.Domain;

public sealed record CanMessageDefinition
{
    public CanMessageDefinition(
        uint Id,
        CanFrameFormat Format,
        string Name,
        int Dlc,
        string Transmitter,
        IEnumerable<CanSignalDefinition> Signals)
    {
        ArgumentNullException.ThrowIfNull(Signals);

        this.Id = Id;
        this.Format = Format;
        this.Name = Name;
        this.Dlc = Dlc;
        this.Transmitter = Transmitter;
        this.Signals = Signals.ToArray();
    }

    public uint Id { get; }

    public CanFrameFormat Format { get; }

    public string Name { get; }

    public int Dlc { get; }

    public string Transmitter { get; }

    public IReadOnlyList<CanSignalDefinition> Signals { get; }
}
