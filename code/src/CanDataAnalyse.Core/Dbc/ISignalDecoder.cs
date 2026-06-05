using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public interface ISignalDecoder
{
    SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal);
}
