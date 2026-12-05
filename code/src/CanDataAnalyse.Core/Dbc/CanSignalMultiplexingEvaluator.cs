using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public static class CanSignalMultiplexingEvaluator
{
    public static bool IsActive(
        CanFrame frame,
        CanMessageDefinition message,
        CanSignalDefinition signal,
        ISignalDecoder decoder)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(decoder);

        if (signal.Multiplexing.Role != CanSignalMultiplexRole.Multiplexed)
            return true;

        var selector = message.Signals.FirstOrDefault(candidate =>
            candidate.Name.Equals(
                signal.Multiplexing.MultiplexerSignalName,
                StringComparison.Ordinal) &&
            candidate.Multiplexing.Role == CanSignalMultiplexRole.Multiplexer);
        if (selector is null)
            return false;

        var decodedSelector = decoder.Decode(frame, selector);
        return decodedSelector.IsSupported &&
            decodedSelector.RawValue is { } rawSelector &&
            rawSelector >= 0 &&
            signal.Multiplexing.IsActive(rawSelector);
    }
}
