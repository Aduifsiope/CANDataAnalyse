using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionMessageCadenceTests
{
    [Test]
    public void ConfirmationDoesNotEraseSilenceSinceTheLastTargetSample()
    {
        var cadence = new BmsInjectionMessageCadence(new(), 100, 1, 0);
        Assert.That(cadence.At(1.1m).IsInsufficient, Is.True);
        Assert.That(cadence.At(1.1m).ConsecutiveExceededIntervals, Is.GreaterThanOrEqualTo(3));
        cadence.Observe(1.11m);
        cadence.Observe(1.21m);
        Assert.That(cadence.At(1.21m).IsInsufficient, Is.False);
    }

    [Test]
    public void A202Point67MillisecondIntervalDoesNotExceedTheDefault200MillisecondTolerance()
    {
        var cadence = new BmsInjectionMessageCadence(new(), 200, 0, 0);
        cadence.Observe(0.20267m);
        Assert.That(cadence.At(0.20267m).ConsecutiveExceededIntervals, Is.Zero);
        Assert.That(cadence.At(0.20267m).IsInsufficient, Is.False);
    }

    [TestCase("0.21999", 0)]
    [TestCase("0.22000", 0)]
    [TestCase("0.22001", 1)]
    [TestCase("0.41999", 1)]
    [TestCase("0.42000", 1)]
    [TestCase("0.61999", 2)]
    [TestCase("0.62000", 2)]
    [TestCase("0.62001", 3)]
    public void SilenceCountsMissingPeriodsAtExactBoundaries(string elapsed, int expected)
    {
        var cadence = new BmsInjectionMessageCadence(new(), 200, 0, 0);
        var result = cadence.At(decimal.Parse(elapsed, System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(result.ConsecutiveExceededIntervals, Is.EqualTo(expected));
        Assert.That(result.IsInsufficient, Is.EqualTo(expected >= 3));
    }

    [Test]
    public void ThreeExceededIntervalsBecomeInsufficientAndANormalIntervalClearsThem()
    {
        var cadence = new BmsInjectionMessageCadence(new(), 200, 0, 0);
        for (var i = 1; i <= 3; i++)
        {
            cadence.Observe(i * 0.221m);
            Assert.That(cadence.At(i * 0.221m).IsInsufficient, Is.EqualTo(i >= 3));
        }
        cadence.Observe(0.663m);
        Assert.That(cadence.At(0.663m).ConsecutiveExceededIntervals, Is.EqualTo(3), "A duplicate timestamp does not prove recovery.");
        cadence.Observe(0.86m);
        Assert.That(cadence.At(0.86m).ConsecutiveExceededIntervals, Is.Zero);
        Assert.That(cadence.At(0.86m).IsInsufficient, Is.False);
    }

    [Test]
    public void SeparateMonitorsAndConfiguredThresholdsAreIndependent()
    {
        var first = new BmsInjectionMessageCadence(new() { AllowedPeriodDeviationPercent = 20, ConsecutiveExceededIntervals = 2 }, 200, 0, 0);
        var second = new BmsInjectionMessageCadence(new(), 200, 0, 0);
        first.Observe(0.241m); first.Observe(0.482m);
        second.Observe(0.2m); second.Observe(0.4m);
        Assert.That(first.At(0.482m).IsInsufficient, Is.True);
        Assert.That(second.At(0.4m).IsInsufficient, Is.False);
    }

    [Test]
    public void ZeroPercentStillAllowsAnExactPeriodAndMissingDataNeverFabricatesCoverage()
    {
        var cadence = new BmsInjectionMessageCadence(new() { AllowedPeriodDeviationPercent = 0, ConsecutiveExceededIntervals = 1 }, 100, 0);
        Assert.That(cadence.At(0).IsInsufficient, Is.True);
        cadence.Observe(0.1m); Assert.That(cadence.At(0.1m).IsInsufficient, Is.False);
        cadence.Observe(0.20001m); Assert.That(cadence.At(0.20001m).IsInsufficient, Is.True);
    }
}
