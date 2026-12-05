using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

// Explicit readers reconstruct validated transport objects; private constructors are never bypassed.
internal static class BmsInjectionResultJson
{
    internal static JsonSerializerOptions Options { get; } = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false), new FrameConverter(), new RequestConverter(), new ReplyConverter() }
    };

    private sealed record FrameData(double TimestampSeconds, uint Id, CanFrameFormat Format, CanFrameKind Kind,
        IReadOnlyList<byte> Data, CanProtocolType Protocol, int? Channel, CanFrameDirection Direction, int DlcCode,
        bool BitRateSwitch, bool ErrorStateIndicator);

    private sealed class FrameConverter : JsonConverter<CanFrame>
    {
        public override CanFrame Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var value = JsonSerializer.Deserialize<FrameData>(ref reader, options) ?? throw new JsonException();
            var frame = value.Protocol switch
            {
                CanProtocolType.ClassicCan when value.Kind == CanFrameKind.Remote => CanFrame.CreateClassicRemoteFrame(value.TimestampSeconds,
                    value.Id, value.Format, value.DlcCode, value.Channel, value.Direction),
                CanProtocolType.ClassicCan when value.Kind == CanFrameKind.Data => CanFrame.CreateClassicDataFrame(value.TimestampSeconds,
                    value.Id, value.Format, value.Data, value.Channel, value.Direction),
                CanProtocolType.CanFd when value.Kind == CanFrameKind.Data => CanFrame.CreateCanFdDataFrame(value.TimestampSeconds,
                    value.Id, value.Format, value.DlcCode, value.Data, channel: value.Channel, direction: value.Direction,
                    bitRateSwitch: value.BitRateSwitch, errorStateIndicator: value.ErrorStateIndicator),
                _ => throw new JsonException("INJECTION_FRAME_INVALID")
            };
            if (frame.DlcCode != value.DlcCode || frame.BitRateSwitch != value.BitRateSwitch ||
                frame.ErrorStateIndicator != value.ErrorStateIndicator || !frame.Data.SequenceEqual(value.Data))
                throw new JsonException("INJECTION_FRAME_INVALID");
            return frame;
        }
        public override void Write(Utf8JsonWriter writer, CanFrame value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new FrameData(value.TimestampSeconds, value.Id, value.Format, value.Kind,
                value.Data, value.Protocol, value.Channel, value.Direction, value.DlcCode, value.BitRateSwitch, value.ErrorStateIndicator), options);
    }

    private sealed record RequestData(ushort ParameterId, uint RawValue, BmsInjectionOperation Operation, byte Sequence, IReadOnlyList<byte> Payload);
    private sealed class RequestConverter : JsonConverter<BmsInjectionRequest>
    {
        public override BmsInjectionRequest Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var value = JsonSerializer.Deserialize<RequestData>(ref reader, options) ?? throw new JsonException();
            var parameter = value.Operation == BmsInjectionOperation.Set ? BmsInjectionParameters.Get(value.ParameterId) : null;
            var result = value.Operation switch
            {
                BmsInjectionOperation.Cancel when value.RawValue == 0 => BmsInjectionRequest.Cancel(value.ParameterId, value.Sequence),
                BmsInjectionOperation.Set when parameter!.Kind == BmsInjectionValueKind.RawBytes => BmsInjectionRequest.RestoreExternalEvidence(value.ParameterId, value.RawValue, value.Sequence),
                BmsInjectionOperation.Set => BmsInjectionRequest.Set(value.ParameterId,
                    (parameter!.Kind == BmsInjectionValueKind.SignedInteger ? unchecked((int)value.RawValue) : (decimal)value.RawValue) * parameter.Resolution!.Value,
                    value.Sequence),
                _ => throw new JsonException("INJECTION_REQUEST_INVALID")
            };
            if (!result.Frame.Data.SequenceEqual(value.Payload)) throw new JsonException("INJECTION_REQUEST_PAYLOAD_MISMATCH");
            return result;
        }
        public override void Write(Utf8JsonWriter writer, BmsInjectionRequest value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new RequestData(value.Parameter.Id, value.RawValue, value.Operation, value.Sequence, value.Frame.Data), options);
    }

    private sealed record ReplyData(BmsInjectionRequest Request, byte ResultCode, OnlineCanFrame Evidence);
    private sealed class ReplyConverter : JsonConverter<BmsInjectionReply>
    {
        public override BmsInjectionReply Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var value = JsonSerializer.Deserialize<ReplyData>(ref reader, options) ?? throw new JsonException();
            if (!BmsInjectionReplies.TryMatch(value.Request, value.Evidence.SessionId, value.Evidence.ChannelIndex, value.Evidence, out var result) ||
                result.ResultCode != value.ResultCode) throw new JsonException("INJECTION_REPLY_INVALID");
            return result;
        }
        public override void Write(Utf8JsonWriter writer, BmsInjectionReply value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new ReplyData(value.Request, value.ResultCode, value.Evidence), options);
    }
}
