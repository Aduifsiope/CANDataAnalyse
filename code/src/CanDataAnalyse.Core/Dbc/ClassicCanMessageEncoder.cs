using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed record CanMessageEncodeResult(
    bool Succeeded,
    IReadOnlyList<byte> Data,
    string? Error)
{
    public static CanMessageEncodeResult Failure(string error) =>
        new(false, Array.Empty<byte>(), error);
}

public sealed class ClassicCanMessageEncoder
{
    private const double IntegerTolerance = 1e-9;

    public CanMessageEncodeResult Encode(
        CanMessageDefinition message,
        IReadOnlyDictionary<string, double> physicalValues)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(physicalValues);
        if (message.Dlc is < 0 or > 8 ||
            message.ProtocolRule.RequiredProtocol == CanProtocolType.CanFd)
        {
            return CanMessageEncodeResult.Failure(
                "The selected DBC message is not a supported Classic CAN message.");
        }

        var occupiedBits = new Dictionary<int, string>();
        foreach (var signal in message.Signals)
        {
            if (!TryGetBitPath(signal, message.Dlc, out var bitPath, out var pathError))
            {
                return CanMessageEncodeResult.Failure(
                    $"Signal '{signal.Name}' is invalid: {pathError}");
            }

            foreach (var bit in bitPath)
            {
                if (occupiedBits.TryGetValue(bit, out var existing))
                {
                    return CanMessageEncodeResult.Failure(
                        $"Signals '{existing}' and '{signal.Name}' overlap at bit {bit}.");
                }

                occupiedBits.Add(bit, signal.Name);
            }
        }

        var data = new byte[message.Dlc];
        foreach (var signal in message.Signals)
        {
            var physicalValue = physicalValues.TryGetValue(signal.Name, out var supplied)
                ? supplied
                : 0d;
            if (!TryConvertToRaw(signal, physicalValue, out var raw, out var error))
            {
                return CanMessageEncodeResult.Failure(
                    $"Signal '{signal.Name}' is invalid: {error}");
            }

            WriteRaw(data, signal, raw);
        }

        return new CanMessageEncodeResult(true, data, null);
    }

    private static bool TryConvertToRaw(
        CanSignalDefinition signal,
        double physicalValue,
        out ulong raw,
        out string error)
    {
        raw = 0;
        error = string.Empty;
        if (!double.IsFinite(physicalValue) ||
            !double.IsFinite(signal.Factor) || signal.Factor == 0 ||
            !double.IsFinite(signal.Offset))
        {
            error = "the value, factor, and offset must be finite and the factor must not be zero.";
            return false;
        }

        if (signal.Minimum is { } minimum && physicalValue < minimum ||
            signal.Maximum is { } maximum && physicalValue > maximum)
        {
            error = "the physical value is outside the DBC minimum/maximum range.";
            return false;
        }

        var rawValue = (physicalValue - signal.Offset) / signal.Factor;
        var rounded = Math.Round(rawValue, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(rawValue) ||
            Math.Abs(rawValue - rounded) > IntegerTolerance * Math.Max(1, Math.Abs(rawValue)))
        {
            error = "the physical value is not exactly representable by the DBC factor and offset.";
            return false;
        }

        if (signal.IsSigned)
        {
            var signedMinimum = signal.Length == 64 ? long.MinValue : -(1L << (signal.Length - 1));
            var signedMaximum = signal.Length == 64 ? long.MaxValue : (1L << (signal.Length - 1)) - 1;
            if (rounded < signedMinimum || rounded > signedMaximum)
            {
                error = "the raw signed value is outside the signal bit range.";
                return false;
            }

            raw = signal.Length == 64
                ? unchecked((ulong)(long)rounded)
                : unchecked((ulong)(long)rounded) & ((1UL << signal.Length) - 1);
            return true;
        }

        var unsignedMaximum = signal.Length == 64
            ? ulong.MaxValue
            : (1UL << signal.Length) - 1;
        if (rounded < 0 || rounded > unsignedMaximum)
        {
            error = "the raw unsigned value is outside the signal bit range.";
            return false;
        }

        raw = (ulong)rounded;
        return true;
    }

    private static bool TryGetBitPath(
        CanSignalDefinition signal,
        int dataLength,
        out int[] bitPath,
        out string error)
    {
        bitPath = Array.Empty<int>();
        error = string.Empty;
        if (signal.StartBit < 0 || signal.Length is < 1 or > 64)
        {
            error = "the bit position or length is outside the supported range.";
            return false;
        }

        var result = new int[signal.Length];
        if (signal.ByteOrder == SignalByteOrder.Intel)
        {
            for (var index = 0; index < signal.Length; index++)
            {
                result[index] = signal.StartBit + index;
            }
        }
        else
        {
            var sourceBit = signal.StartBit;
            for (var index = 0; index < signal.Length; index++)
            {
                result[index] = sourceBit;
                sourceBit = sourceBit % 8 == 0 ? sourceBit + 15 : sourceBit - 1;
            }
        }

        if (result.Any(bit => bit < 0 || bit >= dataLength * 8))
        {
            error = "the signal bit range exceeds the message payload.";
            return false;
        }

        bitPath = result;
        return true;
    }

    private static void WriteRaw(byte[] data, CanSignalDefinition signal, ulong raw)
    {
        if (signal.ByteOrder == SignalByteOrder.Intel)
        {
            for (var bit = 0; bit < signal.Length; bit++)
            {
                SetBit(data, signal.StartBit + bit, (raw & (1UL << bit)) != 0);
            }

            return;
        }

        var targetBit = signal.StartBit;
        for (var bit = signal.Length - 1; bit >= 0; bit--)
        {
            SetBit(data, targetBit, (raw & (1UL << bit)) != 0);
            targetBit = targetBit % 8 == 0 ? targetBit + 15 : targetBit - 1;
        }
    }

    private static void SetBit(byte[] data, int bit, bool value)
    {
        if (!value)
        {
            return;
        }

        data[bit / 8] |= (byte)(1 << (bit % 8));
    }
}
