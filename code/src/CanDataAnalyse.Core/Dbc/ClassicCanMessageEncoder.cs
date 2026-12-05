using System.Numerics;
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
    public CanMessageEncodeResult Encode(
        CanMessageDefinition message,
        IReadOnlyDictionary<string, double> physicalValues) => Encode(message, physicalValues, null);

    public CanMessageEncodeResult Encode(CanMessageDefinition message,
        IReadOnlyDictionary<string, double> physicalValues, IReadOnlyDictionary<string, long>? enumerations)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(physicalValues);
        if (message.Dlc is < 0 or > 8 ||
            message.ProtocolRule.RequiredProtocol == CanProtocolType.CanFd)
        {
            return CanMessageEncodeResult.Failure(
                "The selected DBC message is not a supported Classic CAN message.");
        }

        var activeSignalsResult = ResolveActiveSignals(message, physicalValues, enumerations);
        if (activeSignalsResult.Error is { } activeSignalsError)
            return CanMessageEncodeResult.Failure(activeSignalsError);
        var activeSignals = activeSignalsResult.Signals;

        var occupiedBits = new Dictionary<int, string>();
        foreach (var signal in activeSignals)
        {
            if (signal.ValueKind != SignalValueKind.Integer)
                return CanMessageEncodeResult.Failure($"Signal '{signal.Name}' uses an unsupported floating-point encoding.");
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
        foreach (var signal in activeSignals)
        {
            var physicalValue = physicalValues.TryGetValue(signal.Name, out var supplied)
                ? supplied
                : 0d;
            long? enumRaw = enumerations is not null && enumerations.TryGetValue(signal.Name, out var entry) ? entry : null;
            if (!TryConvertToRaw(signal, physicalValue, enumRaw, out var raw, out var error))
            {
                return CanMessageEncodeResult.Failure(
                    $"Signal '{signal.Name}' is invalid: {error}");
            }

            WriteRaw(data, signal, raw);
        }

        return new CanMessageEncodeResult(true, data, null);
    }

    private static (IReadOnlyList<CanSignalDefinition> Signals, string? Error) ResolveActiveSignals(
        CanMessageDefinition message,
        IReadOnlyDictionary<string, double> physicalValues,
        IReadOnlyDictionary<string, long>? enumerations)
    {
        var multiplexed = message.Signals
            .Where(signal => signal.Multiplexing.Role == CanSignalMultiplexRole.Multiplexed)
            .ToArray();
        if (multiplexed.Length == 0)
            return (message.Signals, null);

        var multiplexers = message.Signals
            .Where(signal => signal.Multiplexing.Role == CanSignalMultiplexRole.Multiplexer)
            .ToArray();
        if (multiplexers.Length != 1 || multiplexed.Any(signal =>
                signal.Multiplexing.MultiplexerSignalName != multiplexers[0].Name))
        {
            return ([], "The message does not use supported single-level multiplexing.");
        }

        var multiplexer = multiplexers[0];
        var physicalValue = physicalValues.TryGetValue(multiplexer.Name, out var supplied)
            ? supplied
            : 0d;
        long? enumRaw = enumerations is not null && enumerations.TryGetValue(multiplexer.Name, out var entry)
            ? entry
            : null;
        if (!TryConvertToRaw(multiplexer, physicalValue, enumRaw, out var raw, out var error) ||
            raw > long.MaxValue)
        {
            return ([], $"Multiplexer signal '{multiplexer.Name}' is invalid: {error}");
        }

        var selector = (long)raw;
        return (message.Signals.Where(signal =>
            signal.Multiplexing.Role != CanSignalMultiplexRole.Multiplexed ||
            signal.Multiplexing.IsActive(selector)).ToArray(), null);
    }

    private static bool TryConvertToRaw(
        CanSignalDefinition signal,
        double physicalValue,
        long? enumRaw,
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

        int CompareBound(double bound) => enumRaw is { } n && double.IsFinite(bound)
            ? CompareScaled(n, signal.Factor, signal.Offset, bound) : physicalValue.CompareTo(bound);
        if (signal.Minimum is { } minimum && CompareBound(minimum) < 0 ||
            signal.Maximum is { } maximum && CompareBound(maximum) > 0)
        {
            error = "the physical value is outside the DBC minimum/maximum range.";
            return false;
        }

        BigInteger integer;
        if (enumRaw is { } known)
        {
            if (!signal.ValueDescriptions.Any(item => item.RawValue == known))
            {
                error = "unknown DBC enumeration value.";
                return false;
            }
            integer = known;
        }
        else if (!TryResolveRaw(physicalValue, signal.Factor, signal.Offset, out integer))
        {
            error = "the physical value is not exactly representable by the DBC factor and offset.";
            return false;
        }

        if (signal.IsSigned)
        {
            var signedLimit = BigInteger.One << (signal.Length - 1);
            if (integer < -signedLimit || integer >= signedLimit)
            {
                error = "the raw signed value is outside the signal bit range.";
                return false;
            }

            raw = (ulong)(integer & ((BigInteger.One << signal.Length) - 1));
            return true;
        }

        var unsignedLimit = BigInteger.One << signal.Length;
        if (integer < 0 || integer >= unsignedLimit)
        {
            error = "the raw unsigned value is outside the signal bit range.";
            return false;
        }

        raw = (ulong)integer;
        return true;
    }

    private static bool TryResolveRaw(double physical, double factor, double offset, out BigInteger integer)
    {
        // Integral input and an unshifted binary scale have an exact integer representation,
        // including the signed 64-bit minimum (whose shortest decimal spelling differs).
        if (offset == 0 && Math.Truncate(physical) == physical && double.IsPow2(Math.Abs(factor)))
        {
            var exponent = Math.ILogB(Math.Abs(factor));
            var numerator = new BigInteger(physical) * Math.Sign(factor);
            integer = exponent <= 0 ? numerator << -exponent : numerator >> exponent;
            return exponent <= 0 || (integer << exponent) == numerator;
        }
        var p = Parts(physical); var o = Parts(offset); var f = Parts(factor);
        var common = Math.Min(p.Exponent, Math.Min(o.Exponent, f.Exponent));
        System.Numerics.BigInteger Scale((System.Numerics.BigInteger Mantissa, int Exponent) x) =>
            x.Mantissa * System.Numerics.BigInteger.Pow(10, x.Exponent - common);
        integer = BigInteger.DivRem(Scale(p) - Scale(o), Scale(f), out var remainder);
        return remainder.IsZero;
    }

    private static int CompareScaled(long raw, double factor, double offset, double bound)
    {
        var f = Parts(factor); var o = Parts(offset); var b = Parts(bound);
        var exponent = Math.Min(f.Exponent, Math.Min(o.Exponent, b.Exponent));
        BigInteger Scale((BigInteger Mantissa, int Exponent) x) => x.Mantissa * BigInteger.Pow(10, x.Exponent - exponent);
        return (raw * Scale(f) + Scale(o)).CompareTo(Scale(b));
    }

    private static (BigInteger Mantissa, int Exponent) Parts(double value)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var parts = value.ToString("R", culture).Split('E');
        var mantissa = parts[0];
        var dot = mantissa.IndexOf('.');
        var exponent = parts.Length == 2 ? int.Parse(parts[1], culture) : 0;
        if (dot >= 0) exponent -= mantissa.Length - dot - 1;
        return (BigInteger.Parse(mantissa.Replace(".", ""), culture), exponent);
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
