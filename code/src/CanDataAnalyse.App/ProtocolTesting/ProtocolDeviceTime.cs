using System.Numerics;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolDeviceTime
{
    internal static decimal ExactSeconds(OnlineCanFrame frame, OnlineAscV1TimestampCapability capability, string prefix)
    {
        if (frame.DeviceRelativeTimeSeconds is null || frame.DeviceTimestampRaw is null || frame.DeviceTimeZeroRaw is null)
            throw new ProtocolInputException(prefix + "_DEVICE_TIME_MISSING");
        if (capability.Scope == CanDeviceTimestampScope.None ||
            frame.Direction == CanFrameDirection.Receive && !capability.ReceiveTimestampAvailable ||
            frame.Direction == CanFrameDirection.Transmit && !capability.SendConfirmationTimestampAvailable ||
            !capability.ReceiveTimestampAvailable && !capability.SendConfirmationTimestampAvailable)
            throw new ProtocolInputException(prefix + "_TIME_SOURCE_UNAVAILABLE");
        if (capability.CounterBitWidth is < 1 or > 64 || !Enum.IsDefined(capability.Scope) ||
            frame.DeviceTimeWrapCount < 0 || frame.DeviceTimeEpoch < 0)
            throw new ProtocolInputException(prefix + "_TIME_METADATA_INVALID");
        var modulus = capability.CounterModulus is { } supplied ? new BigInteger(supplied) : BigInteger.One << capability.CounterBitWidth;
        var raw = frame.DeviceTimestampRaw.Value; var zero = frame.DeviceTimeZeroRaw.Value;
        if (modulus < 2 || modulus > BigInteger.One << capability.CounterBitWidth ||
            raw >= modulus || zero >= modulus || capability.TickDurationNumerator == 0 || capability.TickDurationDenominator == 0)
            throw new ProtocolInputException(prefix + "_TIME_METADATA_INVALID");
        var counts = raw + frame.DeviceTimeWrapCount * modulus - zero;
        if (counts < 0) throw new ProtocolInputException(prefix + "_TIME_METADATA_INVALID");
        var numerator = counts * capability.TickDurationNumerator;
        var denominator = new BigInteger(capability.TickDurationDenominator);
        var whole = BigInteger.DivRem(numerator, denominator, out var remainder);
        decimal seconds;
        try { seconds = (decimal)whole + (decimal)remainder / (decimal)denominator; }
        catch (OverflowException error)
        { throw new ProtocolInputException(prefix + "_TIME_RANGE_UNSUPPORTED", innerException: error); }
        var bits = decimal.GetBits(seconds);
        // Compare exact significands; an epsilon would change equality and inclusive deadline decisions.
        var unscaled = (BigInteger)(uint)bits[0] | (BigInteger)(uint)bits[1] << 32 | (BigInteger)(uint)bits[2] << 64;
        var scale = (bits[3] >> 16) & 0xFF;
        if (unscaled * denominator != numerator * BigInteger.Pow(10, scale))
            throw new ProtocolInputException(prefix + "_TIME_PRECISION_UNSUPPORTED");
        var resolution = (double)capability.TickDurationNumerator / capability.TickDurationDenominator;
        if (frame.DeviceRelativeTimeSeconds != (double)numerator / capability.TickDurationDenominator ||
            frame.Frame.TimestampSeconds != frame.DeviceRelativeTimeSeconds || frame.DeviceTimestampResolutionSeconds != resolution)
            throw new ProtocolInputException(prefix + "_TIME_METADATA_INCONSISTENT");
        return seconds;
    }
}
