using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class DbcMessageCycleTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp() => directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    [Test]
    public void ResolvesCycleAfterParsingRegardlessOfDeclarationOrder()
    {
        var result = Parse("""
            BA_ "GenMsgCycleTime" BO_ 256 20;
            BA_DEF_DEF_ "GenMsgCycleTime" 50;
            BO_ 256 Status: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Other: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "GenMsgCycleTime" INT 0 65535;
            """);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages[0].CycleTime!.Milliseconds, Is.EqualTo(20));
            Assert.That(result.Database.Messages[0].CycleTime!.Source, Is.EqualTo(CanMessageCycleSource.MessageAssignment));
            Assert.That(result.Database.Messages[0].CycleTime!.LineNumber, Is.EqualTo(1));
            Assert.That(result.Database.Messages[1].CycleTime!.Milliseconds, Is.EqualTo(50));
            Assert.That(result.Database.Messages[1].CycleTime!.Source, Is.EqualTo(CanMessageCycleSource.AttributeDefault));
            Assert.That(result.Diagnostics, Is.Empty);
        });
    }

    [TestCase("0", false)]
    [TestCase("-1", true)]
    [TestCase("70000", true)]
    [TestCase("1.5", true)]
    [TestCase("garbage", true)]
    [TestCase("NaN", true)]
    [TestCase("1e999", true)]
    public void ExplicitInvalidOrZeroCycleDoesNotFallBackToAttributeDefault(string value, bool warning)
    {
        var result = Parse($$"""
            BO_ 256 Status: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "GenMsgCycleTime" INT 0 65535;
            BA_DEF_DEF_ "GenMsgCycleTime" 50;
            BA_ "GenMsgCycleTime" BO_ 256 {{value}};
            """);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages, Has.Count.EqualTo(1));
            Assert.That(result.Database.Messages[0].CycleTime, Is.Null);
            Assert.That(result.Database.Messages[0].Signals, Has.Count.EqualTo(1));
            Assert.That(result.Diagnostics.Any(d => d.Code == "DBC_CYCLE_TIME_INVALID"), Is.EqualTo(warning));
            Assert.That(result.Diagnostics.All(d => d.Severity == DbcDiagnosticSeverity.Warning), Is.True);
        });
    }

    [Test]
    public void MissingCycleAndFastCycleDoNotCreateRegularCycle()
    {
        var result = Parse("""
            BO_ 256 Status: 8 ECU
            BA_DEF_ BO_ "GenMsgCycleTimeFast" INT 0 65535;
            BA_ "GenMsgCycleTimeFast" BO_ 256 10;
            """);
        Assert.That(result.Database.Messages.Single().CycleTime, Is.Null);
    }

    [Test]
    public void ResolvesVectorExtendedRawIdWithoutChangingProtocolOrSignals()
    {
        var result = Parse("""
            BO_ 2147483939 Extended: 64 ECU
             SG_ Tail : 504|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "GenMsgCycleTime" FLOAT 0 1000;
            BA_ "GenMsgCycleTime" BO_ 2147483939 0.5;
            """);
        var message = result.Database.Messages.Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.Id, Is.EqualTo(0x123));
            Assert.That(message.Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(message.ProtocolRule.RequiredProtocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(message.Signals.Single().StartBit, Is.EqualTo(504));
            Assert.That(message.CycleTime!.Milliseconds, Is.EqualTo(0.5));
        });
    }

    [Test]
    public void UnknownTargetAndMalformedDefinitionAreNonBlockingDiagnostics()
    {
        var result = Parse("""
            BO_ 256 Status: 8 ECU
            BA_DEF_ BO_ "GenMsgCycleTime" STRING;
            BA_ "GenMsgCycleTime" BO_ 999 10;
            BA_DEF_DEF_ "GenMsgCycleTime" 50;
            """);
        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().CycleTime, Is.Null);
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("DBC_CYCLE_TIME_DEFINITION_INVALID"));
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("DBC_CYCLE_TIME_TARGET_NOT_FOUND"));
        });
    }

    [Test]
    public void RepositoryCyclesRemainReadable()
    {
        var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "../../../../../../assets/temp2.dbc"));
        var result = new CustomDbcParser().ParseFile(path);
        Assert.That(result.Database.Messages.Single(m => m.Name == "b2a_sum_info1").CycleTime!.Milliseconds, Is.EqualTo(100));
        Assert.That(result.Diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error), Is.False);
    }

    [Test]
    public void NegativeAttributeLowerBoundDoesNotInvalidatePositiveCycle()
    {
        var result = Parse("""
            BO_ 256 Status: 8 ECU
            BA_DEF_ BO_ "GenMsgCycleTime" INT -1 1000;
            BA_ "GenMsgCycleTime" BO_ 256 20;
            """);
        Assert.That(result.Database.Messages.Single().CycleTime!.Milliseconds, Is.EqualTo(20));
        Assert.That(result.Diagnostics, Is.Empty);
    }

    [Test]
    public void HugeFiniteCycleWithoutDefinitionIsDiagnosedInsteadOfOverflowing()
    {
        var result = Parse("""
            BO_ 256 Status: 8 ECU
            BA_ "GenMsgCycleTime" BO_ 256 1e99;
            """);
        Assert.That(result.Database.Messages.Single().CycleTime, Is.Null);
        Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("DBC_CYCLE_TIME_INVALID"));
    }

    [Test]
    public void MalformedExplicitAssignmentDoesNotSilentlyUseDefault()
    {
        var result = Parse("""
            BO_ 256 Status: 8 ECU
            BA_DEF_ BO_ "GenMsgCycleTime" INT 0 1000;
            BA_DEF_DEF_ "GenMsgCycleTime" 50;
            BA_ "GenMsgCycleTime" BO_ 256 20
            """);
        Assert.That(result.Database.Messages.Single().CycleTime, Is.Null);
        Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(d =>
            d.Code == "DBC_CYCLE_TIME_INVALID" && d.LineNumber == 4));
    }

    private DbcParseResult Parse(string content)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "sample.dbc");
        File.WriteAllText(path, content);
        return new CustomDbcParser().ParseFile(path);
    }
}
