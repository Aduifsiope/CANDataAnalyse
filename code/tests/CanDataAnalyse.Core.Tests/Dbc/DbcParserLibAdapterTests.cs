using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class DbcParserLibAdapterTests
{
    private const string SampleDbcPath = @"D:\aTemporaryProject\CANDataAnalyse\assets\temp.dbc";

    [Test]
    public void ParseFileReadsSampleMessagesAndSignals()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(SampleDbcPath);

        var message = result.Database.Messages.Single(x => x.Name == "CMOPATIBLE_2");
        Assert.That(message.Id, Is.EqualTo(577));
        Assert.That(message.Dlc, Is.EqualTo(7));
        Assert.That(message.Signals.Select(x => x.Name), Does.Contain("Volt"));
        Assert.That(message.Signals.Select(x => x.Name), Does.Not.Contain("current"));
        Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(diagnostic =>
            diagnostic.Code == "DBC_SIGNAL_OUT_OF_RANGE" &&
            diagnostic.LineNumber == 76));
    }

    [Test]
    public void ParseFileMapsSignalDetails()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(SampleDbcPath);

        var signal = result.Database.Messages
            .Single(x => x.Name == "CMOPATIBLE_2")
            .Signals
            .Single(x => x.Name == "max_Allow_Chg");

        Assert.That(signal.StartBit, Is.EqualTo(16));
        Assert.That(signal.Length, Is.EqualTo(16));
        Assert.That(signal.ByteOrder, Is.EqualTo(SignalByteOrder.Intel));
        Assert.That(signal.IsSigned, Is.True);
        Assert.That(signal.Factor, Is.EqualTo(0.1));
        Assert.That(signal.Offset, Is.EqualTo(0));
    }

    [Test]
    public void ParseFileReadsValueTablesWithChineseText()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(SampleDbcPath);

        var currentStatus = result.Database.Messages
            .SelectMany(x => x.Signals)
            .Single(x => x.Name == "CurrentStatus");

        Assert.That(currentStatus.ValueDescriptions.Select(x => x.Text), Does.Contain("充电"));
        Assert.That(currentStatus.ValueDescriptions.Select(x => x.RawValue), Does.Contain(4));
    }

    [Test]
    public void ParseFileMapsLargeCanIdsToExtendedFrames()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(SampleDbcPath);

        var message = result.Database.Messages.Single(x => x.Name == "VECTOR__INDEPENDENT_SIG_MSG");

        Assert.That(message.Id, Is.EqualTo(3221225472));
        Assert.That(message.Format, Is.EqualTo(CanFrameFormat.Extended));
    }

    [Test]
    public void ParseFileNormalizesVectorExtendedFrameFlag()
    {
        var parser = new DbcParserLibAdapter();
        var path = Path.Combine(
            Path.GetDirectoryName(SampleDbcPath)!,
            "temp2.dbc");

        var result = parser.ParseFile(path);

        var message = result.Database.Messages.Single(
            item => item.Name == "b2a_sum_info1");
        Assert.Multiple(() =>
        {
            Assert.That(message.Id, Is.EqualTo(0x1801FFF4));
            Assert.That(message.Format, Is.EqualTo(CanFrameFormat.Extended));
        });
    }

    [Test]
    public void ParseFileReturnsErrorDiagnosticForMissingFile()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(@"D:\aTemporaryProject\CANDataAnalyse\assets\missing.dbc");

        Assert.That(result.Diagnostics.Any(x => x.Severity == DbcDiagnosticSeverity.Error && x.Code == "DBC_FILE_NOT_FOUND"), Is.True);
        Assert.That(result.Database.Messages, Is.Empty);
    }

    [Test]
    public void ParseFileSupportsSingleLevelMultiplexingAndExtendedRanges()
    {
        var filePath = WriteDbc(
            "multiplexed.dbc",
            """
            BO_ 2561151729 DT_BMS_CellUpload_18A812F1: 8 ECU
             SG_ FrameSequence M : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ HeaderValue m0 : 8|8@1+ (1,0) [0|255] "" ECU
             SG_ CellVoltage m1 : 8|16@1+ (1,0) [0|65535] "mV" ECU
            SG_MUL_VAL_ 2561151729 CellVoltage FrameSequence 1-255;
            """);
        var result = new DbcParserLibAdapter().ParseFile(filePath);
        var message = result.Database.Messages.Single();
        var signals = message.Signals.ToDictionary(signal => signal.Name);

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(message.Id, Is.EqualTo(0x18A812F1));
            Assert.That(message.Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(signals.Keys, Is.EquivalentTo(new[] { "FrameSequence", "HeaderValue", "CellVoltage" }));
            Assert.That(signals["FrameSequence"].Multiplexing.Role,
                Is.EqualTo(CanSignalMultiplexRole.Multiplexer));
            Assert.That(signals["HeaderValue"].Multiplexing.MultiplexerSignalName,
                Is.EqualTo("FrameSequence"));
            Assert.That(signals["HeaderValue"].Multiplexing.Ranges,
                Is.EqualTo(new[] { new CanSignalMultiplexRange(0, 0) }));
            Assert.That(signals["CellVoltage"].Multiplexing.Ranges,
                Is.EqualTo(new[] { new CanSignalMultiplexRange(1, 255) }));
        });
    }

    [Test]
    public void ParseFileRejectsNestedMultiplexingExplicitly()
    {
        var path = WriteDbc("nested-multiplexed.dbc", """
            BO_ 100 NestedMessage: 8 ECU
             SG_ Root M : 0|4@1+ (1,0) [0|15] "" ECU
             SG_ Nested m1M : 4|4@1+ (1,0) [0|15] "" ECU
             SG_ Child m2 : 8|8@1+ (1,0) [0|255] "" ECU
            SG_MUL_VAL_ 100 Child Nested 2-2;
            """);

        var result = new DbcParserLibAdapter().ParseFile(path);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().Signals.Select(signal => signal.Name),
                Is.EqualTo(new[] { "Root" }));
            Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(diagnostic =>
                diagnostic.Code == "DBC_NESTED_MULTIPLEXING_UNSUPPORTED"));
        });
    }

    [Test]
    public void ParseFileResolvesExplicitInferredAndCompatibleCanProtocols()
    {
        var filePath = WriteDbc(
            "can-fd-protocols.dbc",
            """
            BO_ 2147483939 ExplicitFd: 64 ECU
             SG_ Tail : 504|8@1+ (1,0) [0|255] "" ECU
            BO_ 292 InferredFd: 12 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 293 Compatible: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "VFrameFormat" ENUM "StandardCAN","ExtendedCAN","StandardCAN_FD","ExtendedCAN_FD";
            BA_ "VFrameFormat" BO_ 2147483939 3;
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);
        var explicitFd = result.Database.Messages.Single(message => message.Name == "ExplicitFd");
        var inferredFd = result.Database.Messages.Single(message => message.Name == "InferredFd");
        var compatible = result.Database.Messages.Single(message => message.Name == "Compatible");

        Assert.Multiple(() =>
        {
            Assert.That(explicitFd.Id, Is.EqualTo(0x123));
            Assert.That(explicitFd.Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(explicitFd.ProtocolRule.RequiredProtocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(explicitFd.ProtocolRule.Source, Is.EqualTo(CanMessageProtocolRuleSource.VFrameFormatAssignment));
            Assert.That(inferredFd.ProtocolRule.RequiredProtocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(inferredFd.ProtocolRule.Source, Is.EqualTo(CanMessageProtocolRuleSource.PayloadLengthInference));
            Assert.That(compatible.ProtocolRule.RequiredProtocol, Is.Null);
            Assert.That(compatible.ProtocolRule.Source, Is.EqualTo(CanMessageProtocolRuleSource.UnspecifiedCompatibility));
        });
    }

    [Test]
    public void ParseFileAppliesVFrameFormatDefaultWhenMessageHasNoAssignment()
    {
        var filePath = WriteDbc(
            "can-protocol-default.dbc",
            """
            BO_ 291 ClassicByDefault: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "VFrameFormat" ENUM "StandardCAN","ExtendedCAN","StandardCAN_FD","ExtendedCAN_FD";
            BA_DEF_DEF_ "VFrameFormat" "StandardCAN";
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);
        var message = result.Database.Messages.Single();

        Assert.Multiple(() =>
        {
            Assert.That(message.ProtocolRule.RequiredProtocol, Is.EqualTo(CanProtocolType.ClassicCan));
            Assert.That(message.ProtocolRule.Source, Is.EqualTo(CanMessageProtocolRuleSource.VFrameFormatDefault));
        });
    }

    [Test]
    public void ParseFileRejectsSignalsOutsideDeclaredMessagePayload()
    {
        var filePath = WriteDbc(
            "signal-outside-payload.dbc",
            """
            BO_ 256 ShortMessage: 8 ECU
             SG_ InvalidTail : 504|8@1+ (1,0) [0|255] "" ECU
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().Signals, Is.Empty);
            Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(diagnostic =>
                diagnostic.Severity == DbcDiagnosticSeverity.Warning &&
                diagnostic.Code == "DBC_SIGNAL_OUT_OF_RANGE" &&
                diagnostic.LineNumber == 2));
        });
    }

    [TestCase(false, 0, 65, "1")]
    [TestCase(false, 7, 65, "0")]
    [TestCase(true, 0, 0, "1")]
    [TestCase(true, 0, 65, "1")]
    public void ParseFileRejectsSignalsOutsideSupportedBitLength(
        bool independentContainer,
        int startBit,
        int length,
        string byteOrder)
    {
        var messageDeclaration = independentContainer
            ? "BO_ 3221225472 VECTOR__INDEPENDENT_SIG_MSG: 0 Vector__XXX"
            : "BO_ 256 Message: 64 ECU";
        var filePath = WriteDbc(
            $"unsupported-signal-length-{independentContainer}-{byteOrder}-{length}.dbc",
            $"""
            {messageDeclaration}
             SG_ InvalidLength : {startBit}|{length}@{byteOrder}+ (1,0) [0|1] "" ECU
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().Signals, Is.Empty);
            Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(diagnostic =>
                diagnostic.Severity == DbcDiagnosticSeverity.Warning &&
                diagnostic.Code == "DBC_SIGNAL_LENGTH_UNSUPPORTED" &&
                diagnostic.LineNumber == 2));
        });
    }

    [Test]
    public void ParseFileRejectsNegativeVFrameFormatAssignmentIndex()
    {
        var filePath = WriteDbc(
            "negative-vframe-format.dbc",
            """
            BO_ 256 Message: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "VFrameFormat" ENUM "StandardCAN","ExtendedCAN","StandardCAN_FD","ExtendedCAN_FD";
            BA_ "VFrameFormat" BO_ 256 -1;
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages, Is.Empty);
            Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(diagnostic =>
                diagnostic.Code == "DBC_VFRAMEFORMAT_INVALID" &&
                diagnostic.LineNumber == 4));
        });
    }

    [Test]
    public void ParseFileSupportsScientificNotationInSignalNumbers()
    {
        var filePath = WriteDbc(
            "scientific-numbers.dbc",
            """
            BO_ 100 ScientificMessage: 8 ECU
             SG_ Voltage : 0|16@1+ (1e-3,-2.5E+1) [-1e2|1E3] "V" ECU
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);
        var signal = result.Database.Messages.Single().Signals.Single();

        Assert.Multiple(() =>
        {
            Assert.That(signal.Factor, Is.EqualTo(0.001d));
            Assert.That(signal.Offset, Is.EqualTo(-25d));
            Assert.That(signal.Minimum, Is.EqualTo(-100d));
            Assert.That(signal.Maximum, Is.EqualTo(1000d));
            Assert.That(result.Diagnostics, Is.Empty);
        });
    }

    [Test]
    public void ParseFileAppliesValDescriptionsDeclaredAfterSignal()
    {
        var filePath = WriteDbc(
            "value-descriptions.dbc",
            """
            BO_ 100 StatusMessage: 8 ECU
             SG_ Status : 0|8@1+ (1,0) [0|255] "" ECU
            VAL_ 100 Status 0 "Off" 1 "On" 2 "Fault";
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);
        var descriptions = result.Database.Messages.Single().Signals.Single().ValueDescriptions;

        Assert.Multiple(() =>
        {
            Assert.That(descriptions.Select(item => item.RawValue), Is.EqualTo(new long[] { 0, 1, 2 }));
            Assert.That(descriptions.Select(item => item.Text), Is.EqualTo(new[] { "Off", "On", "Fault" }));
            Assert.That(result.Diagnostics, Is.Empty);
        });
    }

    [Test]
    public void ParseFileReportsUnsupportedSignalDeclarationInsteadOfDroppingItSilently()
    {
        var filePath = WriteDbc(
            "unsupported-signal.dbc",
            """
            BO_ 100 UnsupportedMessage: 8 ECU
             SG_ Broken : this is not a supported signal definition
            """);

        var result = new DbcParserLibAdapter().ParseFile(filePath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().Signals, Is.Empty);
            Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(item =>
                item.Severity == DbcDiagnosticSeverity.Error &&
                item.Code == "DBC_SIGNAL_UNSUPPORTED" &&
                item.LineNumber == 2));
        });
    }

    [Test]
    public void BrokenMessageClearsPreviousSignalOwner()
    {
        var path = WriteDbc("broken-message.dbc", """
            BO_ 100 First: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ invalid Second: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 200 Third: 8 ECU
             SG_ C : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var result = new DbcParserLibAdapter().ParseFile(path);
        Assert.That(result.Database.Messages.First().Signals.Select(x => x.Name), Is.EqualTo(new[] { "A" }));
        Assert.That(result.Database.Messages.Last().Signals.Select(x => x.Name), Is.EqualTo(new[] { "C" }));
        Assert.That(result.Diagnostics.Any(x => x.Code == "DBC_MESSAGE_UNSUPPORTED" && x.LineNumber == 3), Is.True);
        Assert.That(result.Diagnostics.Any(x => x.Code == "DBC_SIGNAL_WITHOUT_MESSAGE" && x.LineNumber == 4), Is.True);
    }

    [Test]
    public void ParseFileAppliesFloatingSignalValueType()
    {
        var path = WriteDbc("float-signal.dbc", """
            BO_ 100 FloatMessage: 8 ECU
             SG_ Temperature : 0|32@1+ (1,0) [-100|100] "degC" ECU
            SIG_VALTYPE_ 100 Temperature : 1;
            """);

        var result = new DbcParserLibAdapter().ParseFile(path);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().Signals.Single().ValueKind,
                Is.EqualTo(SignalValueKind.Float32));
            Assert.That(result.Diagnostics, Is.Empty);
        });
    }

    [Test]
    public void ParseFileRejectsUnknownFloatingSignalTypeInsteadOfDecodingItAsInteger()
    {
        var path = WriteDbc("unknown-float-signal.dbc", """
            BO_ 100 FloatMessage: 8 ECU
             SG_ Temperature : 0|32@1+ (1,0) [-100|100] "degC" ECU
            SIG_VALTYPE_ 100 Temperature : 3;
            """);

        var result = new DbcParserLibAdapter().ParseFile(path);

        Assert.Multiple(() =>
        {
            Assert.That(result.Database.Messages.Single().Signals, Is.Empty);
            Assert.That(result.Diagnostics, Has.Some.Matches<DbcParseDiagnostic>(item =>
                item.Code == "DBC_SIGNAL_VALUE_TYPE_UNSUPPORTED"));
        });
    }

    private static string WriteDbc(string fileName, string content)
    {
        var filePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }
}
