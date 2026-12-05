using System.Globalization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionFrameEvidence(string Role, string Timing, string Identity, string Data,
    string Note, string Trace, OnlineCanFrame? Source = null)
{
    internal string CopyText => string.Join(Environment.NewLine, Role, Timing, Identity, Data, Note, Trace).TrimEnd();

    internal static BmsInjectionFrameEvidence Received(string role, OnlineCanFrame frame, string? note = null)
    {
        var time = frame.DeviceRelativeTimeSeconds is { } seconds ? seconds.ToString("R", CultureInfo.InvariantCulture) + " s" : "不可用";
        return new(role, $"设备时间：{time} · CAN{(long)frame.ChannelIndex + 1} · {Direction(frame.Direction)} · 帧序号 #{frame.SessionSequence}",
            Describe(frame.Frame.Id, frame.Frame.Format, frame.Frame.Kind, frame.Frame.DlcCode, frame.Frame.Protocol), Bytes(frame.Frame.Data), note ?? "实际接收帧",
            $"会话：{frame.SessionId}\n时间域：{frame.DeviceTimeDomainId ?? "--"} · 纪元：{frame.DeviceTimeEpoch}\n" +
            $"设备原始计数：{frame.DeviceTimestampRaw?.ToString(CultureInfo.InvariantCulture) ?? "--"} · 零点：{frame.DeviceTimeZeroRaw?.ToString(CultureInfo.InvariantCulture) ?? "--"} · 回绕：{frame.DeviceTimeWrapCount}\n" +
            $"秒每 tick：{frame.DeviceTimestampResolutionSeconds?.ToString("R", CultureInfo.InvariantCulture) ?? "--"}\n主机采集：{frame.HostTimestamp:O}", frame);
    }

    internal static BmsInjectionFrameEvidence? Request(BmsInjectionExecutionResult execution, int? channel)
    {
        if (execution.Request is not { } request) return null;
        var submitted = execution.SubmissionTime;
        var where = channel is { } index ? $"CAN{(long)index + 1}" : "通道未记录";
        var timing = submitted is { } time ? $"主机提交：{time.LocalTimestamp:O} · {where} · Tx 请求记录" : $"未确认提交时刻 · {where} · 请求定义";
        var sdk = execution.SendResult is { } sent ? sent.Succeeded ? "成功" : "失败" : "未返回";
        return new(submitted is null ? "注入请求（未确认提交）" : "注入请求（提交记录）", timing,
            Describe(request.Frame.Id, request.Frame.Format, request.Frame.Kind, request.Frame.DlcCode, request.Frame.Protocol), Bytes(request.Frame.Data),
            $"SDK 返回：{sdk}；BMS 确认：{(execution.InjectionConfirmed ? "成功" : "未确认")}。请求记录不是总线回读帧。",
            $"请求序号：{request.Sequence}\n主机提交原始 tick：{submitted?.MonotonicTicks.ToString(CultureInfo.InvariantCulture) ?? "--"}");
    }

    private static string Describe(uint id, CanFrameFormat format, CanFrameKind kind, int dlc, CanProtocolType protocol) =>
        $"CAN ID：0x{id:X} · {(protocol == CanProtocolType.CanFd ? "CAN FD" : "Classic CAN")} · {(format == CanFrameFormat.Extended ? "扩展" : "标准")} · {(kind == CanFrameKind.Remote ? "远程帧" : "数据帧")} · DLC {dlc}";
    private static string Bytes(IEnumerable<byte> bytes) => "Data：" + (bytes.Any() ? string.Join(" ", bytes.Select(value => value.ToString("X2"))) : "（无负载）");
    private static string Direction(CanFrameDirection direction) => direction switch { CanFrameDirection.Receive => "Rx", CanFrameDirection.Transmit => "Tx", _ => "方向未知" };
}
