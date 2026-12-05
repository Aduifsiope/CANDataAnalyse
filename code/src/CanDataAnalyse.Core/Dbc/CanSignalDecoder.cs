using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed class CanSignalDecoder : ISignalDecoder
{
    public SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal)
    {
        if (signal.Length <= 0 || signal.Length > 64)
        {
            return new SignalDecodeResult(false, null, "Signal length must be between 1 and 64 bits.");
        }

        if (signal.StartBit < 0)
        {
            return new SignalDecodeResult(false, null, "Signal bit range exceeds frame payload.");
        }

        ulong raw;
        if (signal.ByteOrder == SignalByteOrder.Intel)
        {
            var endBitExclusive = (long)signal.StartBit + signal.Length;
            if (endBitExclusive > frame.Data.Count * 8)
            {
                return new SignalDecodeResult(false, null, "Signal bit range exceeds frame payload.");
            }

            raw = ExtractIntelRaw(frame.Data, signal.StartBit, signal.Length);
        }
        else if (!TryExtractMotorolaRaw(frame.Data, signal.StartBit, signal.Length, out raw))
        {
            return new SignalDecodeResult(false, null, "Signal bit range exceeds frame payload.");
        }

        var rawValue = signal.IsSigned
            ? SignExtend(raw, signal.Length)
            : raw <= long.MaxValue ? (long?)raw : null;
        double numericRaw;
        if (signal.ValueKind == SignalValueKind.Float32)
        {
            if (signal.Length != 32)
                return new SignalDecodeResult(false, null, "A Float32 signal must be 32 bits long.");
            numericRaw = BitConverter.Int32BitsToSingle(unchecked((int)(uint)raw));
        }
        else if (signal.ValueKind == SignalValueKind.Float64)
        {
            if (signal.Length != 64)
                return new SignalDecodeResult(false, null, "A Float64 signal must be 64 bits long.");
            numericRaw = BitConverter.Int64BitsToDouble(unchecked((long)raw));
        }
        else
        {
            numericRaw = signal.IsSigned ? rawValue!.Value : (double)raw;
        }
        var physicalValue = numericRaw * signal.Factor + signal.Offset;
        if (!double.IsFinite(physicalValue))
        {
            return new SignalDecodeResult(false, null, "Decoded physical value is not finite.");
        }

        return new SignalDecodeResult(true, physicalValue, null, rawValue);
    }

    private static ulong ExtractIntelRaw(IReadOnlyList<byte> data, int startBit, int length)
    {
        ulong raw = 0;

        for (var bit = 0; bit < length; bit++)
        {
            var sourceBit = startBit + bit;
            var sourceByteIndex = sourceBit / 8;
            var sourceBitIndex = sourceBit % 8;

            if (((data[sourceByteIndex] >> sourceBitIndex) & 1) == 1)
            {
                raw |= 1UL << bit;
            }
        }

        return raw;
    }

    private static bool TryExtractMotorolaRaw(
        IReadOnlyList<byte> data,
        int startBit,
        int length,
        out ulong raw)
    {
        raw = 0;
        var sourceBit = startBit;

        for (var bit = 0; bit < length; bit++)
        {
            if (sourceBit < 0 || sourceBit >= data.Count * 8)
            {
                raw = 0;
                return false;
            }

            var sourceByteIndex = sourceBit / 8;
            var sourceBitIndex = sourceBit % 8;
            raw = (raw << 1) | (uint)((data[sourceByteIndex] >> sourceBitIndex) & 1);
            sourceBit = sourceBitIndex == 0 ? sourceBit + 15 : sourceBit - 1;
        }

        return true;
    }

    private static long SignExtend(ulong raw, int length)
    {
        if (length == 64)
        {
            return unchecked((long)raw);
        }

        var signBit = 1UL << (length - 1);
        if ((raw & signBit) == 0)
        {
            return (long)raw;
        }

        var mask = ~((1UL << length) - 1);
        return unchecked((long)(raw | mask));
    }
}
