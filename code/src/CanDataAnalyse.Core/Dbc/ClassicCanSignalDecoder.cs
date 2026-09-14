using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed class ClassicCanSignalDecoder : ISignalDecoder
{
    private readonly CanSignalDecoder _decoder = new();

    public SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal) =>
        _decoder.Decode(frame, signal);
}
