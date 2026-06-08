using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

public sealed record SignalTimeSeries
{
    public SignalTimeSeries(
        SelectedSignal signal,
        IEnumerable<double> timestamps,
        IEnumerable<double> values)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(timestamps);
        ArgumentNullException.ThrowIfNull(values);

        Signal = signal;
        Timestamps = Array.AsReadOnly(timestamps.ToArray());
        Values = Array.AsReadOnly(values.ToArray());

        if (Timestamps.Count != Values.Count)
        {
            throw new ArgumentException("Signal timestamps and values must have the same length.");
        }
    }

    public SelectedSignal Signal { get; }

    public IReadOnlyList<double> Timestamps { get; }

    public IReadOnlyList<double> Values { get; }
}
