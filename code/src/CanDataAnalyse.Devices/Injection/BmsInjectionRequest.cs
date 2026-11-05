using System.Buffers.Binary;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionOperation : byte { Set = 0, Cancel = 1 }

public sealed class BmsInjectionRequest
{
    public const uint RequestCanId = 0x18FF7AE5;
    public const uint ReplyCanId = 0x18FF7BE5;
    public static TimeSpan ReplyTimeout { get; } = TimeSpan.FromSeconds(1);

    private BmsInjectionRequest(BmsInjectionParameter parameter, uint rawValue,
        BmsInjectionOperation operation, byte sequence)
    {
        Parameter = parameter; RawValue = rawValue; Operation = operation; Sequence = sequence;
        Span<byte> payload = stackalloc byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, parameter.Id);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[2..], rawValue);
        payload[6] = (byte)operation;
        payload[7] = sequence;
        Frame = CanDeviceFrame.CreateClassicDataFrame(RequestCanId, CanFrameFormat.Extended, payload);
    }

    public BmsInjectionParameter Parameter { get; }
    public uint RawValue { get; }
    public BmsInjectionOperation Operation { get; }
    public byte Sequence { get; }
    public CanDeviceFrame Frame { get; }

    internal BmsInjectionRequest WithSequence(byte sequence) =>
        new(Parameter, RawValue, Operation, sequence);

    public static BmsInjectionRequest Set(ushort parameterId, decimal value, byte sequence)
    {
        var parameter = BmsInjectionParameters.Get(parameterId);
        return new(parameter, parameter.Encode(value), BmsInjectionOperation.Set, sequence);
    }

    public static BmsInjectionRequest SetRaw(ushort parameterId, ReadOnlySpan<byte> valueBytes, byte sequence)
    {
        var parameter = BmsInjectionParameters.Get(parameterId);
        if (parameter.Kind != BmsInjectionValueKind.RawBytes)
            throw new ArgumentException("Physical parameters require an explicitly scaled value.", nameof(parameterId));
        if (valueBytes.Length != 4)
            throw new ArgumentException("An external parameter requires exactly four raw bytes.", nameof(valueBytes));
        return new(parameter, BinaryPrimitives.ReadUInt32LittleEndian(valueBytes), BmsInjectionOperation.Set, sequence);
    }

    public static BmsInjectionRequest Cancel(ushort parameterId, byte sequence) =>
        new(BmsInjectionParameters.Get(parameterId), 0, BmsInjectionOperation.Cancel, sequence);
}
