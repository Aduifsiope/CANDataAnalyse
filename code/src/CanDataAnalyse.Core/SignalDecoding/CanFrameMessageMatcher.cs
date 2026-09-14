using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

internal static class CanFrameMessageMatcher
{
    public static CanFrameMessageMatchKind Match(
        CanFrame frame,
        CanMessageDefinition message)
    {
        var requiredProtocol = message.ProtocolRule.RequiredProtocol;
        if (requiredProtocol is null)
        {
            return CanFrameMessageMatchKind.CompatibleMatch;
        }

        return requiredProtocol == frame.Protocol
            ? CanFrameMessageMatchKind.StrictMatch
            : CanFrameMessageMatchKind.ProtocolMismatch;
    }
}

internal enum CanFrameMessageMatchKind
{
    StrictMatch,
    CompatibleMatch,
    ProtocolMismatch
}
