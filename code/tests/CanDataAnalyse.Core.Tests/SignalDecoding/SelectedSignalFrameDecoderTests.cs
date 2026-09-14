using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Tests.SignalDecoding;

public sealed class SelectedSignalFrameDecoderTests
{
    [Test]
    public void DecodesOnlySelectedSignalsAndPreservesFrameOrder()
    {
        var speed = Signal("Speed", 0, 8);
        var temperature = Signal("Temperature", 8, 8);
        var database = Database(Message(0x100, CanFrameFormat.Standard, speed, temperature));
        var selected = Selected(0x100, CanFrameFormat.Standard, "Status", "Speed");
        var decoder = new SelectedSignalFrameDecoder(database, new[] { selected });

        decoder.ProcessFrame(Frame(2, 0x100, CanFrameFormat.Standard, 11, 21));
        decoder.ProcessFrame(Frame(1, 0x100, CanFrameFormat.Standard, 10, 20));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Series, Has.Count.EqualTo(1));
            Assert.That(result.Series[0].Signal, Is.EqualTo(selected));
            Assert.That(result.Series[0].Timestamps, Is.EqualTo(new[] { 2d, 1d }));
            Assert.That(result.Series[0].Values, Is.EqualTo(new[] { 11d, 10d }));
            Assert.That(result.Summary.TotalFrames, Is.EqualTo(2));
            Assert.That(result.Summary.MissingSignals, Is.Empty);
        });
    }

    [Test]
    public void MatchesMessagesByCanIdAndFrameFormat()
    {
        var standardSignal = Signal("Value", 0, 8, factor: 1);
        var extendedSignal = Signal("Value", 0, 8, factor: 10);
        var database = Database(
            Message(0x123, CanFrameFormat.Standard, standardSignal),
            Message(0x123, CanFrameFormat.Extended, extendedSignal));
        var selected = Selected(0x123, CanFrameFormat.Extended, "ExtendedMessage", "Value");
        var decoder = new SelectedSignalFrameDecoder(database, new[] { selected });

        decoder.ProcessFrame(Frame(0, 0x123, CanFrameFormat.Standard, 2));
        decoder.ProcessFrame(Frame(1, 0x123, CanFrameFormat.Extended, 3));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Series[0].Values, Is.EqualTo(new[] { 30d }));
            Assert.That(result.Summary.UnknownFrameCount, Is.EqualTo(0));
        });
    }

    [Test]
    public void PreservesRawValuesAlongsideScaledPhysicalValues()
    {
        var signal = Signal("State", 0, 8, factor: 10, offset: 2);
        var database = Database(Message(0x100, CanFrameFormat.Standard, signal));
        var selected = Selected(0x100, CanFrameFormat.Standard, "Status", "State");
        var decoder = new SelectedSignalFrameDecoder(database, new[] { selected });

        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        var series = decoder.BuildResult().Series.Single();

        Assert.Multiple(() =>
        {
            Assert.That(series.Values, Is.EqualTo(new[] { 12d }));
            Assert.That(series.RawValues, Is.EqualTo(new long?[] { 1 }));
        });
    }

    [Test]
    public void KnownMessageWithoutSelectedSignalsIsNotUnknown()
    {
        var database = Database(
            Message(0x100, CanFrameFormat.Standard, Signal("A", 0, 8)),
            Message(0x200, CanFrameFormat.Standard, Signal("B", 0, 8)));
        var selected = Selected(0x200, CanFrameFormat.Standard, "Message200", "B");
        var decoder = new SelectedSignalFrameDecoder(database, new[] { selected });

        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Summary.UnknownFrameCount, Is.EqualTo(0));
            Assert.That(result.Summary.UnknownCanIds, Is.Empty);
            Assert.That(result.Summary.ObservedMessages, Is.EqualTo(
                new[] { new ObservedMessageKey(0x100, CanFrameFormat.Standard) }));
            Assert.That(result.Summary.MissingSignals, Is.EqualTo(new[] { selected }));
        });
    }

    [Test]
    public void CountsUnknownFramesAndReturnsSortedUniqueIds()
    {
        var decoder = new SelectedSignalFrameDecoder(
            Database(Message(0x100, CanFrameFormat.Standard, Signal("A", 0, 8))),
            Array.Empty<SelectedSignal>());

        decoder.ProcessFrame(Frame(0, 0x300, CanFrameFormat.Standard, 1));
        decoder.ProcessFrame(Frame(1, 0x200, CanFrameFormat.Standard, 1));
        decoder.ProcessFrame(Frame(2, 0x300, CanFrameFormat.Standard, 1));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Summary.UnknownFrameCount, Is.EqualTo(3));
            Assert.That(result.Summary.UnknownCanIds, Is.EqualTo(new uint[] { 0x200, 0x300 }));
        });
    }

    [Test]
    public void ExplicitProtocolMismatchIsDiagnosedWithoutDecodingOrMarkingMessageObserved()
    {
        var signal = Signal("Value", 0, 8);
        var message = Message(
            0x100,
            CanFrameFormat.Standard,
            new CanMessageProtocolRule(
                CanProtocolType.ClassicCan,
                CanMessageProtocolRuleSource.VFrameFormatAssignment),
            signal);
        var selected = Selected(0x100, CanFrameFormat.Standard, "Status", "Value");
        var decoder = new SelectedSignalFrameDecoder(Database(message), new[] { selected });

        decoder.ProcessFrame(CanFrame.CreateCanFdDataFrame(
            0,
            0x100,
            CanFrameFormat.Standard,
            1,
            new byte[] { 42 }));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Series.Single().Values, Is.Empty);
            Assert.That(result.Summary.ProtocolMismatchFrameCount, Is.EqualTo(1));
            Assert.That(result.Summary.UnknownFrameCount, Is.EqualTo(0));
            Assert.That(result.Summary.ObservedMessages, Is.Empty);
        });
    }

    [Test]
    public void UnspecifiedShortMessageCompatiblyDecodesClassicAndCanFdFrames()
    {
        var signal = Signal("Value", 0, 8);
        var selected = Selected(0x100, CanFrameFormat.Standard, "Status", "Value");
        var decoder = new SelectedSignalFrameDecoder(
            Database(Message(0x100, CanFrameFormat.Standard, signal)),
            new[] { selected });

        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        decoder.ProcessFrame(CanFrame.CreateCanFdDataFrame(
            1,
            0x100,
            CanFrameFormat.Standard,
            1,
            new byte[] { 2 }));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Series.Single().Values, Is.EqualTo(new[] { 1d, 2d }));
            Assert.That(result.Summary.CompatibleProtocolMatchCount, Is.EqualTo(2));
            Assert.That(result.Summary.ProtocolMismatchFrameCount, Is.EqualTo(0));
        });
    }

    [Test]
    public void CountsDecodeFailuresAndMarksZeroPointSignalsMissing()
    {
        var shortPayloadSignal = Signal("NeedsSecondByte", 8, 8);
        var nonFiniteSignal = Signal("NonFinite", 0, 8, factor: double.PositiveInfinity);
        var database = Database(Message(
            0x100,
            CanFrameFormat.Standard,
            shortPayloadSignal,
            nonFiniteSignal));
        var shortSelected = Selected(0x100, CanFrameFormat.Standard, "Status", "NeedsSecondByte");
        var nonFiniteSelected = Selected(0x100, CanFrameFormat.Standard, "Status", "NonFinite");
        var unresolvedSelected = Selected(0x100, CanFrameFormat.Standard, "Status", "MissingDefinition");
        var decoder = new SelectedSignalFrameDecoder(
            database,
            new[] { shortSelected, nonFiniteSelected, unresolvedSelected });

        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Summary.DecodeFailureCount, Is.EqualTo(2));
            Assert.That(result.Summary.MissingSignals,
                Is.EqualTo(new[] { shortSelected, nonFiniteSelected, unresolvedSelected }));
            Assert.That(result.Series.All(series => series.Values.Count == 0), Is.True);
        });
    }

    [Test]
    public void InvalidSignalDefinitionDoesNotInterruptOtherSignalsOrFrames()
    {
        var invalidSignal = Signal("HugeStart", int.MaxValue, 8);
        var validSignal = Signal("Value", 0, 8);
        var database = Database(Message(0x100, CanFrameFormat.Standard, invalidSignal, validSignal));
        var invalidSelected = Selected(0x100, CanFrameFormat.Standard, "Status", "HugeStart");
        var validSelected = Selected(0x100, CanFrameFormat.Standard, "Status", "Value");
        var decoder = new SelectedSignalFrameDecoder(database, new[] { invalidSelected, validSelected });

        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        decoder.ProcessFrame(Frame(1, 0x100, CanFrameFormat.Standard, 2));
        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(result.Summary.DecodeFailureCount, Is.EqualTo(2));
            Assert.That(result.Summary.MissingSignals, Is.EqualTo(new[] { invalidSelected }));
            Assert.That(
                result.Series.Single(series => series.Signal == validSelected).Values,
                Is.EqualTo(new[] { 1d, 2d }));
        });
    }

    [Test]
    public void BuildResultReturnsSnapshotUnaffectedByLaterFrames()
    {
        var signal = Signal("Value", 0, 8);
        var selected = Selected(0x100, CanFrameFormat.Standard, "Status", "Value");
        var decoder = new SelectedSignalFrameDecoder(
            Database(Message(0x100, CanFrameFormat.Standard, signal)),
            new[] { selected });

        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        var first = decoder.BuildResult();
        decoder.ProcessFrame(Frame(1, 0x100, CanFrameFormat.Standard, 2));
        var second = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(first.Series[0].Values, Is.EqualTo(new[] { 1d }));
            Assert.That(second.Series[0].Values, Is.EqualTo(new[] { 1d, 2d }));
        });
    }

    [Test]
    public void BuildResultCollectionsCannotBeModified()
    {
        var selected = Selected(0x100, CanFrameFormat.Standard, "Status", "Value");
        var decoder = new SelectedSignalFrameDecoder(
            Database(Message(0x100, CanFrameFormat.Standard, Signal("Value", 0, 8))),
            new[] { selected });
        decoder.ProcessFrame(Frame(0, 0x100, CanFrameFormat.Standard, 1));
        decoder.ProcessFrame(Frame(1, 0x200, CanFrameFormat.Standard, 2));

        var result = decoder.BuildResult();

        Assert.Multiple(() =>
        {
            Assert.That(() => ((IList<SignalTimeSeries>)result.Series).Add(result.Series[0]),
                Throws.InstanceOf<NotSupportedException>());
            Assert.That(() => ((IList<double>)result.Series[0].Timestamps)[0] = 99,
                Throws.InstanceOf<NotSupportedException>());
            Assert.That(() => ((IList<double>)result.Series[0].Values)[0] = 99,
                Throws.InstanceOf<NotSupportedException>());
            Assert.That(() => ((IList<long?>)result.Series[0].RawValues!)[0] = 99,
                Throws.InstanceOf<NotSupportedException>());
            Assert.That(() => ((IList<uint>)result.Summary.UnknownCanIds)[0] = 0,
                Throws.InstanceOf<NotSupportedException>());
        });
    }

    private static CanSignalDefinition Signal(
        string name,
        int startBit,
        int length,
        double factor = 1,
        double offset = 0) =>
        new(
            name,
            startBit,
            length,
            SignalByteOrder.Intel,
            false,
            factor,
            offset,
            null,
            null,
            string.Empty,
            Array.Empty<string>(),
            Array.Empty<CanValueDescription>());

    private static CanMessageDefinition Message(
        uint id,
        CanFrameFormat format,
        params CanSignalDefinition[] signals) =>
        new(id, format, format == CanFrameFormat.Standard ? "Status" : "ExtendedMessage", 8, "ECU", signals);

    private static CanMessageDefinition Message(
        uint id,
        CanFrameFormat format,
        CanMessageProtocolRule protocolRule,
        params CanSignalDefinition[] signals) =>
        new(
            id,
            format,
            format == CanFrameFormat.Standard ? "Status" : "ExtendedMessage",
            8,
            "ECU",
            signals,
            protocolRule);

    private static CanDatabase Database(params CanMessageDefinition[] messages) => new(messages);

    private static SelectedSignal Selected(
        uint id,
        CanFrameFormat format,
        string messageName,
        string signalName) =>
        new(id, format, messageName, signalName, string.Empty, "#1f77b4", true);

    private static CanFrame Frame(
        double timestamp,
        uint id,
        CanFrameFormat format,
        params byte[] data) =>
        CanFrame.CreateDataFrame(timestamp, id, format, data);
}
