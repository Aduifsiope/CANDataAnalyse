using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestCaseDefinitionTests
{
    [TestCase(20, CanMessageCycleSource.MessageAssignment, TestDataValiditySource.DbcMessageCycle)]
    [TestCase(200, CanMessageCycleSource.AttributeDefault, TestDataValiditySource.DbcAttributeDefault)]
    public void AutomaticValidityIsOneCycleNotThree(double cycle, CanMessageCycleSource source, TestDataValiditySource expected)
    {
        var message = new CanMessageDefinition(256, CanFrameFormat.Standard, "Status", 8, "ECU", [],
            CycleTime: new(cycle, source, 9));
        var actual = TestDataValidityResolver.Resolve(new(), message);
        Assert.That(actual, Is.EqualTo(new ResolvedTestDataValidity(cycle, expected, 9)));
    }

    [Test]
    public void MissingCycleUsesDefaultAndManualOverridesWithoutChangingMessage()
    {
        var message = new CanMessageDefinition(256, CanFrameFormat.Standard, "Status", 8, "ECU", []);
        Assert.Multiple(() =>
        {
            Assert.That(TestDataValidityResolver.Resolve(new(), message),
                Is.EqualTo(new ResolvedTestDataValidity(100, TestDataValiditySource.Fallback100Milliseconds, null)));
            Assert.That(TestDataValidityResolver.Resolve(new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 150 }, message),
                Is.EqualTo(new ResolvedTestDataValidity(150, TestDataValiditySource.ManualOverride, null)));
            Assert.That(message.CycleTime, Is.Null);
        });
    }

    [Test]
    public void ManualZeroIsKeptWithoutFallingBackToTheDbcCycle()
    {
        var message = new CanMessageDefinition(256, CanFrameFormat.Standard, "Status", 8, "ECU", [],
            CycleTime: new(500, CanMessageCycleSource.MessageAssignment, 9));
        Assert.That(TestDataValidityResolver.Resolve(new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 0 }, message),
            Is.EqualTo(new ResolvedTestDataValidity(0, TestDataValiditySource.ManualOverride, null)));
    }

    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.MaxValue)]
    public void InvalidManualValueCannotBecomeInfiniteValidity(double value)
    {
        var message = new CanMessageDefinition(256, CanFrameFormat.Standard, "Status", 8, "ECU", []);
        Assert.Throws<ArgumentOutOfRangeException>(() => TestDataValidityResolver.Resolve(
            new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = value }, message));
    }

    [Test]
    public void VersionAndCopyHaveDifferentIdentityContracts()
    {
        var source = new TestCaseDefinition { Rules = [new() { Name = "first" }, new() { Name = "second" }] };
        var version = TestCaseIdentity.NewVersion(source, "2.0");
        var copy = TestCaseIdentity.CopyAsIndependent(source);
        Assert.Multiple(() =>
        {
            Assert.That(version.Id, Is.EqualTo(source.Id));
            Assert.That(version.Rules.Select(r => r.Id), Is.EqualTo(source.Rules.Select(r => r.Id)));
            Assert.That(copy.Id, Is.Not.EqualTo(source.Id));
            Assert.That(copy.UserVersion, Is.EqualTo("1.0"));
            Assert.That(copy.Rules.Select(r => r.Id).Intersect(source.Rules.Select(r => r.Id)), Is.Empty);
            Assert.That(TestCaseIdentity.CopyRule(source.Rules[0]).Id, Is.Not.EqualTo(source.Rules[0].Id));
            Assert.That(source.UserVersion, Is.EqualTo("1.0"));
        });
        Assert.Throws<ArgumentException>(() => TestCaseIdentity.NewVersion(source, "1.0"));
    }
}
