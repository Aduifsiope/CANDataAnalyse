using System.Numerics;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.ProtocolTesting;

public readonly record struct TestSignalValue(decimal? NumericValue, long? RawValue, string? InvalidReason);

// Shared by passive rules and active injection checks; neither path compares rounded display values.
public sealed class TestSignalValueDecoder
{
    private readonly CanMessageDefinition? message;
    private readonly CanSignalDefinition signal;
    private readonly CanSignalDecoder decoder = new();
    private readonly bool isEnum;
    private readonly CanSignalDefinition rawSignal;

    public TestSignalValueDecoder(CanSignalDefinition signal)
        : this((null, signal))
    {
    }

    public TestSignalValueDecoder(CanMessageDefinition message, CanSignalDefinition signal)
        : this((message ?? throw new ArgumentNullException(nameof(message)), signal))
    {
    }

    private TestSignalValueDecoder((CanMessageDefinition? Message, CanSignalDefinition Signal) definition)
    {
        message = definition.Message;
        signal = definition.Signal ?? throw new ArgumentNullException(nameof(definition.Signal));
        isEnum = signal.ValueDescriptions.Count > 0;
        rawSignal = new(signal.Name, signal.StartBit, signal.Length,
            signal.ByteOrder, signal.IsSigned, 1, 0, signal.Minimum, signal.Maximum, signal.Unit,
            signal.Receivers, signal.ValueDescriptions, signal.ValueKind, signal.Multiplexing);
    }

    public bool IsActive(CanFrame frame) =>
        message is null || CanSignalMultiplexingEvaluator.IsActive(frame, message, signal, decoder);

    public TestSignalValue Decode(CanFrame frame, CanProtocolType? requiredProtocol)
    {
        var result = decoder.Decode(frame, isEnum ? rawSignal : signal);
        string? invalid = requiredProtocol is { } required && required != frame.Protocol
            ? "PROTOCOL_MISMATCH" : !result.IsSupported ? "DECODE_INVALID" : null;
        decimal? numeric = null;
        if (invalid is null)
        {
            if (signal.ValueKind is SignalValueKind.Float32 or SignalValueKind.Float64)
            {
                if (result.PhysicalValue is { } physical &&
                    TestConditionComparison.TryDecimal(physical, out var floatingValue))
                    numeric = floatingValue;
                else
                    invalid = "NUMERIC_PRECISION_UNSUPPORTED";
            }
            else if (result.RawValue is not { } raw) invalid = "NUMERIC_PRECISION_UNSUPPORTED";
            else if (TestConditionComparison.TryDecimal(signal.Factor, out var factor) &&
                TestConditionComparison.TryDecimal(signal.Offset, out var offset) && TryPhysicalValue(raw, factor, offset, out var physical))
                numeric = physical;
            else if (!isEnum) invalid = "NUMERIC_PRECISION_UNSUPPORTED";
        }
        return new(numeric, result.RawValue, invalid);
    }

    private static bool TryPhysicalValue(long raw, decimal factor, decimal offset, out decimal value)
    {
        var scaled = raw * TestConditionComparison.Scaled(factor) + TestConditionComparison.Scaled(offset);
        var scale = 28;
        while (scale > 0 && scaled % 10 == 0) { scaled /= 10; scale--; }
        var coefficient = BigInteger.Abs(scaled);
        value = 0;
        if (coefficient >= BigInteger.One << 96) return false;
        value = new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)(coefficient >> 64)), scaled.Sign < 0, (byte)scale);
        return true;
    }
}
