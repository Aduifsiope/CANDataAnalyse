namespace CanDataAnalyse.Core.Domain;

public sealed record CanMessageCycleTime
{
    public CanMessageCycleTime(double milliseconds, CanMessageCycleSource source, int? lineNumber = null)
    {
        if (!double.IsFinite(milliseconds) || milliseconds <= 0 || milliseconds > TimeSpan.MaxValue.TotalMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(milliseconds));
        if (!Enum.IsDefined(source))
            throw new ArgumentOutOfRangeException(nameof(source));
        Milliseconds = milliseconds;
        Source = source;
        LineNumber = lineNumber;
    }

    public double Milliseconds { get; }
    public CanMessageCycleSource Source { get; }
    public int? LineNumber { get; }
}

public enum CanMessageCycleSource { MessageAssignment, AttributeDefault }
