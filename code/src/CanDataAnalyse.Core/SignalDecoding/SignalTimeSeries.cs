using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

public sealed record SignalTimeSeries
{
    public SignalTimeSeries(
        SelectedSignal signal,
        IEnumerable<double> timestamps,
        IEnumerable<double> values,
        IEnumerable<long?>? rawValues = null)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(timestamps);
        ArgumentNullException.ThrowIfNull(values);

        Signal = signal;
        Timestamps = Array.AsReadOnly(timestamps.ToArray());
        Values = Array.AsReadOnly(values.ToArray());
        RawValues = rawValues is null
            ? null
            : Array.AsReadOnly(rawValues.ToArray());

        if (Timestamps.Count != Values.Count)
        {
            throw new ArgumentException("Signal timestamps and values must have the same length.");
        }

        if (RawValues is not null && RawValues.Count != Values.Count)
        {
            throw new ArgumentException("Signal raw values and values must have the same length.");
        }
    }

    public SelectedSignal Signal { get; }

    public IReadOnlyList<double> Timestamps { get; }

    public IReadOnlyList<double> Values { get; }

    public IReadOnlyList<long?>? RawValues { get; }
}
