using System.Globalization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestConditionComparisonTests
{
    [TestCase(TestComparison.GreaterOrEqual, "59.9", 60, 0, false)]
    [TestCase(TestComparison.GreaterOrEqual, "60", 60, 0, true)]
    [TestCase(TestComparison.Greater, "60", 60, 0, false)]
    [TestCase(TestComparison.Greater, "60.1", 60, 0, true)]
    [TestCase(TestComparison.Less, "60", 60, 0, false)]
    [TestCase(TestComparison.Less, "59.9", 60, 0, true)]
    [TestCase(TestComparison.LessOrEqual, "60.1", 60, 0, false)]
    [TestCase(TestComparison.LessOrEqual, "60", 60, 0, true)]
    [TestCase(TestComparison.Equal, "59.9", 60, .1, true)]
    [TestCase(TestComparison.Equal, "59.899999999999999999999999999", 60, .1, false)]
    [TestCase(TestComparison.NotEqual, "60.1", 60, .1, false)]
    [TestCase(TestComparison.NotEqual, "60.100000000000000000000000001", 60, .1, true)]
    public void NumericComparisonKeepsExactBoundaries(TestComparison comparison, string actual, double expected, double tolerance, bool match)
        => Assert.That(TestConditionComparison.EvaluateValue(decimal.Parse(actual, CultureInfo.InvariantCulture), null, comparison,
            TestOperand.Numeric(expected), TestOperand.Numeric(tolerance)), Is.EqualTo(match));

    [TestCase(TestComparison.Equal, 1, true)]
    [TestCase(TestComparison.Equal, 2, false)]
    [TestCase(TestComparison.NotEqual, 1, false)]
    [TestCase(TestComparison.NotEqual, 2, true)]
    public void EnumComparisonUsesRawValue(TestComparison comparison, long raw, bool match) => Assert.That(
        TestConditionComparison.EvaluateValue(999, raw, comparison, TestOperand.Enum(1, "ON"), null), Is.EqualTo(match));

    [TestCase(TestComparison.Inside, "-1.0000000000000000000000000001", false)]
    [TestCase(TestComparison.Inside, "-1", true)]
    [TestCase(TestComparison.Inside, "1", true)]
    [TestCase(TestComparison.Inside, "1.0000000000000000000000000001", false)]
    [TestCase(TestComparison.Outside, "-1.0000000000000000000000000001", true)]
    [TestCase(TestComparison.Outside, "-1", false)]
    [TestCase(TestComparison.Outside, "1", false)]
    [TestCase(TestComparison.Outside, "1.0000000000000000000000000001", true)]
    public void ClosedIntervalsDoNotRoundValuesAtEitherEndpoint(TestComparison comparison, string actual, bool match) => Assert.That(
        TestConditionComparison.EvaluateValue(decimal.Parse(actual, CultureInfo.InvariantCulture), null, comparison,
            TestOperand.Numeric(-1), null, TestOperand.Numeric(1)), Is.EqualTo(match));

    [TestCase(false)]
    [TestCase(true)]
    public void DecimalExtremesDoNotOverflow(bool negative)
    {
        var actual = negative ? decimal.MinValue : decimal.MaxValue;
        Assert.That(TestConditionComparison.EvaluateValue(actual, null, TestComparison.Equal, TestOperand.Numeric(0), TestOperand.Numeric(1)), Is.False);
        Assert.That(TestConditionComparison.EvaluateValue(actual, null, TestComparison.NotEqual, TestOperand.Numeric(0), TestOperand.Numeric(1)), Is.True);
    }

    [TestCase("missing_sample")]
    [TestCase("missing_numeric")]
    [TestCase("missing_raw")]
    [TestCase("expired")]
    [TestCase("decode_invalid")]
    [TestCase("negative_age")]
    [TestCase("bad_validity")]
    [TestCase("unresolved")]
    [TestCase("unsupported")]
    [TestCase("bad_tolerance")]
    public void UnavailableOrInvalidEvidenceRemainsUnknown(string scenario)
    {
        var sample = Sample(); var comparison = TestComparison.Equal; var expected = TestOperand.Numeric(60); var tolerance = TestOperand.Numeric(0);
        switch (scenario)
        {
            case "missing_sample": sample = null; break;
            case "missing_numeric": sample = sample with { NumericValue = null }; break;
            case "missing_raw": sample = sample with { EnumRawValue = null }; expected = TestOperand.Enum(1, "ON"); break;
            case "expired": sample = sample with { AgeMilliseconds = 100.0001m }; break;
            case "decode_invalid": sample = sample with { InvalidReason = "DECODE_INVALID" }; break;
            case "negative_age": sample = sample with { AgeMilliseconds = -.001m }; break;
            case "bad_validity": sample = sample with { DataValidity = new(double.NaN, TestDataValiditySource.ManualOverride, null) }; break;
            case "unresolved": expected = TestOperand.Reference("Missing"); break;
            case "unsupported": comparison = (TestComparison)99; break;
            case "bad_tolerance": tolerance = TestOperand.Numeric(-1); break;
        }
        Assert.That(TestConditionComparison.EvaluateEvidence(sample, comparison, expected, tolerance), Is.Null);
    }

    [Test]
    public void AgeExactlyAtValidityStillHasAComparableValue() => Assert.That(TestConditionComparison.EvaluateEvidence(
        Sample() with { AgeMilliseconds = 100 }, TestComparison.Equal, TestOperand.Numeric(60), TestOperand.Numeric(0)), Is.True);

    private static ProtocolSampleEvidence Sample() => new(new(0x101, CanFrameFormat.Standard, null, "Response", "Voltage", "V"),
        1, 0, 60, 600, null, new("sample.asc", 1, 1, 1), null, new(100, TestDataValiditySource.Fallback100Milliseconds, null));
}
