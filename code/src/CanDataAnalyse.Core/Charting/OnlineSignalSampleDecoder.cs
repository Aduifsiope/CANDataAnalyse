using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Charting;

public readonly record struct OnlineSignalSample(
    SelectedSignal Signal,
    long SessionSequence,
    double TimeSeconds,
    double Value,
    long? RawValue);

public sealed class OnlineSignalSampleDecoder
{
    private readonly ISignalDecoder _decoder;
    private readonly Dictionary<(uint Id, CanFrameFormat Format), MessageBinding> _bindings;

    public OnlineSignalSampleDecoder(
        CanDatabase database,
        IEnumerable<SelectedSignal> selections,
        ISignalDecoder? decoder = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(selections);

        _decoder = decoder ?? new CanSignalDecoder();
        var selected = selections.ToArray();
        _bindings = new();
        foreach (var message in database.Messages)
        {
            var signals = selected
                .Where(signal => signal.MessageId == message.Id &&
                    signal.MessageFormat == message.Format)
                .Select(signal => (
                    Selection: signal,
                    Definition: message.Signals.FirstOrDefault(definition =>
                        definition.Name.Equals(signal.SignalName, StringComparison.Ordinal))))
                .Where(pair => pair.Definition is not null)
                .Select(pair => new SignalBinding(pair.Selection, pair.Definition!))
                .ToArray();
            if (signals.Length > 0)
                _bindings.Add((message.Id, message.Format), new MessageBinding(message, signals));
        }
    }

    public void Decode(
        CanFrame frame,
        long sessionSequence,
        double? deviceTimeSeconds,
        Action<OnlineSignalSample> onSample)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(onSample);
        if (!deviceTimeSeconds.HasValue || !double.IsFinite(deviceTimeSeconds.Value) ||
            !_bindings.TryGetValue((frame.Id, frame.Format), out var binding) ||
            binding.Message.ProtocolRule.RequiredProtocol is { } required &&
            required != frame.Protocol)
        {
            return;
        }

        foreach (var signal in binding.Signals)
        {
            if (!CanSignalMultiplexingEvaluator.IsActive(
                    frame,
                    binding.Message,
                    signal.Definition,
                    _decoder))
            {
                continue;
            }

            var result = _decoder.Decode(frame, signal.Definition);
            if (result.IsSupported && result.PhysicalValue is { } value && double.IsFinite(value))
            {
                onSample(new OnlineSignalSample(
                    signal.Selection,
                    sessionSequence,
                    deviceTimeSeconds.Value,
                    value,
                    result.RawValue));
            }
        }
    }

    private sealed record MessageBinding(
        CanMessageDefinition Message,
        IReadOnlyList<SignalBinding> Signals);

    private sealed record SignalBinding(
        SelectedSignal Selection,
        CanSignalDefinition Definition);
}
