namespace CanDataAnalyse.Core.Domain;

public sealed record CanMessageProtocolRule(
    CanProtocolType? RequiredProtocol,
    CanMessageProtocolRuleSource Source)
{
    public static CanMessageProtocolRule InferFromPayloadLength(int dataLength) =>
        dataLength > 8
            ? new CanMessageProtocolRule(
                CanProtocolType.CanFd,
                CanMessageProtocolRuleSource.PayloadLengthInference)
            : new CanMessageProtocolRule(
                null,
                CanMessageProtocolRuleSource.UnspecifiedCompatibility);
}

public enum CanMessageProtocolRuleSource
{
    UnspecifiedCompatibility,
    PayloadLengthInference,
    VFrameFormatDefault,
    VFrameFormatAssignment
}
