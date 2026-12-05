using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolSignalIdentityText
{
    internal static string Kind(CanFrameFormat format, CanProtocolType? protocol) =>
        $"{(format == CanFrameFormat.Extended ? "扩展帧" : "标准帧")} · {Protocol(protocol)}";

    internal static string Protocol(CanProtocolType? protocol) => protocol switch
    {
        CanProtocolType.ClassicCan => "Classic CAN",
        CanProtocolType.CanFd => "CAN FD",
        _ => "Classic / FD 兼容"
    };

    internal static string Signal(TestSignalReference reference) =>
        $"0x{reference.MessageId:X} [{Kind(reference.Format, reference.RequiredProtocol)}] / {reference.MessageName} / {reference.SignalName}";
}
