using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartYAxisTickAlignment
{
    public ChartYAxisTickAlignment(
        ChartSeriesKey key,
        double value,
        double step,
        bool isReference,
        bool isParticipant)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Alignment value must be finite.", nameof(value));
        }

        if (!double.IsFinite(step))
        {
            throw new ArgumentException("Alignment step must be finite.", nameof(step));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);

        Key = key;
        Value = value;
        Step = step;
        IsReference = isReference;
        IsParticipant = isParticipant;
    }

    public ChartSeriesKey Key { get; init; }

    public double Value { get; init; }

    public double Step { get; init; }

    public bool IsReference { get; init; }

    public bool IsParticipant { get; init; }
}
