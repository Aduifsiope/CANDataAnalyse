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

        Assert.That(result.Diagnostics.Any(x => x.Severity == DbcDiagnosticSeverity.Warning && x.Code == "DBC_MULTIPLEXED_SIGNAL"), Is.True);
    }
}
