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
        Assert.That(message.Signals.Select(x => x.Name), Does.Contain("current"));
    }

    [Test]
    public void ParseFileMapsSignalDetails()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(SampleDbcPath);

        var signal = result.Database.Messages
            .Single(x => x.Name == "CMOPATIBLE_2")
            .Signals
            .Single(x => x.Name == "current");

        Assert.That(signal.StartBit, Is.EqualTo(48));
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
    public void ParseFileReturnsWarningDiagnosticForMultiplexedSignal()
    {
        var filePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "multiplexed.dbc");
        File.WriteAllText(
            filePath,
            """
            VERSION ""
            NS_ :
            BS_:
            BU_: ECU
            BO_ 100 MultiplexedMessage: 8 ECU
             SG_ Mux M : 0|4@1+ (1,0) [0|15] "" ECU
             SG_ Speed m1 : 8|16@1+ (0.1,0) [0|6553.5] "km/h" ECU
            """);
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(filePath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics.Any(x =>
                x.Severity == DbcDiagnosticSeverity.Warning &&
                x.Code == "DBC_MULTIPLEXED_SIGNAL"), Is.True);
            Assert.That(result.Database.Messages.Single().Signals, Is.Empty,
                "Unsupported multiplexed signals must not be decoded as ordinary signals.");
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

    private static string WriteDbc(string fileName, string content)
    {
        var filePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }
}
