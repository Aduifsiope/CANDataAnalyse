using System.Globalization;
using System.Numerics;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.ProtocolTesting;

public static class TestConditionComparison
{
    public static bool? EvaluateEvidence(ProtocolSampleEvidence? sample, TestComparison comparison, TestOperand? expected, TestOperand? tolerance, TestOperand? upper = null)
    {
        if (sample is null || sample.InvalidReason is not null || sample.AgeMilliseconds < 0 ||
            !TryDecimal(sample.DataValidity.Milliseconds, out var validity) || validity < 0 || sample.AgeMilliseconds > validity) return null;
        return EvaluateValue(sample.NumericValue, sample.EnumRawValue, comparison, expected, tolerance, upper);
    }

    public static bool? EvaluateValue(decimal? numeric, long? raw, TestComparison comparison, TestOperand? expected, TestOperand? tolerance, TestOperand? upper = null)
    {
        if (expected is null || expected.Parameter is not null) return null;
        if (expected.Enumeration is { } enumeration)
        {
            if (raw is null || expected.Number is not null) return null;
            return comparison switch { TestComparison.Equal => raw == enumeration.RawValue, TestComparison.NotEqual => raw != enumeration.RawValue, _ => null };
        }
        if (numeric is not { } actual || expected.Number is not { } number || !TryDecimal(number, out var value)) return null;
        if (comparison is TestComparison.Inside or TestComparison.Outside)
        {
            if (upper?.Number is not { } limit || upper.Parameter is not null || upper.Enumeration is not null ||
                !TryDecimal(limit, out var maximum) || maximum < value) return null;
            var inside = value <= actual && actual <= maximum;
            return comparison == TestComparison.Inside ? inside : !inside;
        }
        if (comparison is TestComparison.Equal or TestComparison.NotEqual)
        {
            if (tolerance?.Number is not { } margin || tolerance.Parameter is not null || tolerance.Enumeration is not null ||
                !TryDecimal(margin, out var distanceLimit) || distanceLimit < 0) return null;
            // Preserve exact tolerance boundaries without subtracting opposite-sign decimal extremes.
            var within = BigInteger.Abs(Scaled(actual) - Scaled(value)) <= Scaled(distanceLimit);
            return comparison == TestComparison.Equal ? within : !within;
        }
        return comparison switch
        {
            TestComparison.Greater => actual > value, TestComparison.GreaterOrEqual => actual >= value,
            TestComparison.Less => actual < value, TestComparison.LessOrEqual => actual <= value, _ => null
        };
    }

    internal static bool TryDecimal(double value, out decimal exact) => ExactLogTime.TryNumber(value.ToString("R", CultureInfo.InvariantCulture), out exact);
    internal static BigInteger Scaled(decimal value)
    {
        var bits = decimal.GetBits(value);
        var integer = (BigInteger)(uint)bits[0] + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        integer *= BigInteger.Pow(10, 28 - ((bits[3] >> 16) & 0xFF));
        return bits[3] < 0 ? -integer : integer;
    }
}
