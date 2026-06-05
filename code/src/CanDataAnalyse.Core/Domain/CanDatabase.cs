namespace CanDataAnalyse.Core.Domain;

public sealed record CanDatabase
{
    public CanDatabase(IEnumerable<CanMessageDefinition> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        Messages = messages.ToArray();
    }

    public IReadOnlyList<CanMessageDefinition> Messages { get; }
}
