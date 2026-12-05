using System.Buffers.Binary;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionOperation : byte { Set = 0, Cancel = 1 }

public sealed class BmsInjectionRequest
{
    public const uint RequestCanId = 0x18FF7AE5;
    public const uint ReplyCanId = 0x18FF7BE5;
    public const ushort ClearAllCommandId = 0xFFFF;
    public const ushort SetAllCellVoltagesCommandId = 0xFFFE;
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
        var raw = BinaryPrimitives.ReadUInt32LittleEndian(valueBytes);
        if (raw > 1) throw new ArgumentOutOfRangeException(nameof(valueBytes), "External signals only accept 0 or 1.");
        return new(parameter, raw, BmsInjectionOperation.Set, sequence);
    }

    // Preserve wire evidence from before the external-signal range clarification, not new requests.
    internal static BmsInjectionRequest RestoreExternalEvidence(ushort parameterId, uint raw, byte sequence)
    {
        var parameter = BmsInjectionParameters.Get(parameterId);
        if (parameter.Kind != BmsInjectionValueKind.RawBytes) throw new ArgumentException("Not an external signal.", nameof(parameterId));
        return new(parameter, raw, BmsInjectionOperation.Set, sequence);
    }

    public static BmsInjectionRequest Cancel(ushort parameterId, byte sequence)
    {
        if (parameterId == SetAllCellVoltagesCommandId)
            throw new ArgumentException("The all-cell voltage command only supports setting. Cancel cells individually or clear all injections.", nameof(parameterId));
        return parameterId == ClearAllCommandId ? ClearAll(sequence) :
            new(BmsInjectionParameters.Get(parameterId), 0, BmsInjectionOperation.Cancel, sequence);
    }

    public static BmsInjectionRequest SetAllCellVoltages(decimal volts, byte sequence) =>
        Set(SetAllCellVoltagesCommandId, volts, sequence);

    public static BmsInjectionRequest ClearAll(byte sequence) =>
        new(BmsInjectionParameters.ClearAllCommand, 0, BmsInjectionOperation.Cancel, sequence);
}
