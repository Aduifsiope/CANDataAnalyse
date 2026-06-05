using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed class ClassicCanSignalDecoder : ISignalDecoder
{
    public SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal)
    {
        if (signal.ByteOrder == SignalByteOrder.Motorola)
        {
            return new SignalDecodeResult(false, null, "Motorola signal decoding is not implemented in milestone 2.");
        }

        if (signal.Length <= 0 || signal.Length > 64)
        {
            return new SignalDecodeResult(false, null, "Signal length must be between 1 and 64 bits.");
        }

        if (signal.StartBit < 0 || signal.StartBit + signal.Length > frame.Data.Count * 8)
        {
            return new SignalDecodeResult(false, null, "Signal bit range exceeds frame payload.");
        }

        var raw = ExtractIntelRaw(frame.Data, signal.StartBit, signal.Length);
        var signedRaw = signal.IsSigned ? SignExtend(raw, signal.Length) : (long)raw;
        var physicalValue = signedRaw * signal.Factor + signal.Offset;

        return new SignalDecodeResult(true, physicalValue, null);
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
