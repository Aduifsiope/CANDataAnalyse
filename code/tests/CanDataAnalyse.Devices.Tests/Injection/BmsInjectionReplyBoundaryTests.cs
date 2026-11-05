using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionReplyBoundaryTests
{
    private static readonly Guid Session = Guid.Parse("0669aa65-78da-47b1-8563-cb798f3b811f");
    private static readonly byte[] Success = { 1, 1, 0x74, 0x0E, 0, 0, 0, 42 };
    private static BmsInjectionRequest Request() => BmsInjectionRequest.Set(0x0101, 3.7m, 42);

    private static OnlineCanFrame Envelope(CanFrame? frame = null) => new(Session, "virtual", "device-1", 1,
        CanFrameDirection.Receive, DateTimeOffset.UnixEpoch, 12345, 100, "domain-1", 0, 1, 0.001,
        1, 0, 23, frame ?? CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, Success, 1, CanFrameDirection.Receive));

    [TestCase(0), TestCase(1), TestCase(2), TestCase(3), TestCase(4), TestCase(5), TestCase(7)]
    public void EachWrongEchoByteIsUnmatchedNotAnOperationFailure(int index)
    {
        var data = Success.ToArray();data[index] ^= 1;
        var candidate = Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, data, 1, CanFrameDirection.Receive));
        Assert.That(BmsInjectionReplies.TryMatch(Request(), Session, 1, candidate, out var reply), Is.False);
        Assert.That(reply, Is.Null);
    }

    private static IEnumerable<TestCaseData> WrongSources()
    {
        yield return new TestCaseData(Envelope() with { SessionId = Guid.NewGuid() }).SetName("RejectsOtherSession");
        yield return new TestCaseData(Envelope() with { ChannelIndex = 0 }).SetName("RejectsOtherChannel");
        yield return new TestCaseData(Envelope() with { Direction = CanFrameDirection.Transmit }).SetName("RejectsTransmitEcho");
        yield return new TestCaseData(Envelope() with { Direction = CanFrameDirection.Unknown }).SetName("RejectsUnknownDirection");
        yield return new TestCaseData(Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.RequestCanId,
            CanFrameFormat.Extended, Success, 1, CanFrameDirection.Receive))).SetName("RejectsRequestCanId");
        yield return new TestCaseData(Envelope(CanFrame.CreateClassicDataFrame(1, 0x123,
            CanFrameFormat.Standard, Success, 1, CanFrameDirection.Receive))).SetName("RejectsStandardFrame");
        yield return new TestCaseData(Envelope(CanFrame.CreateClassicRemoteFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, 8, 1, CanFrameDirection.Receive))).SetName("RejectsRemoteFrame");
        yield return new TestCaseData(Envelope(CanFrame.CreateCanFdDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, 8, Success, 1, CanFrameDirection.Receive))).SetName("RejectsCanFdFrame");
        yield return new TestCaseData(Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, Success.Take(7).ToArray(), 1, CanFrameDirection.Receive))).SetName("RejectsWrongDlc");
        yield return new TestCaseData(Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, Success, 0, CanFrameDirection.Receive))).SetName("RejectsContradictoryInnerChannel");
        yield return new TestCaseData(Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, Success, 1, CanFrameDirection.Transmit))).SetName("RejectsContradictoryInnerDirection");
    }

    [TestCaseSource(nameof(WrongSources))]
    public void OnlyTheExactReceiveSourceAndClassicExtendedDataShapeCanMatch(OnlineCanFrame frame)
    {
        Assert.That(BmsInjectionReplies.TryMatch(Request(), Session, 1, frame, out var reply), Is.False);
        Assert.That(reply, Is.Null);
    }

    private static IEnumerable<int> ResultCodes() => Enumerable.Range(0, 256);

    [TestCaseSource(nameof(ResultCodes))]
    public void MatchingResultCodesArePreservedAndOnlyZeroConfirmsSuccess(int resultCode)
    {
        var data = Success.ToArray();data[6] = (byte)resultCode;
        var request = Request();
        var frame = Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, data, 1, CanFrameDirection.Receive));
        Assert.That(BmsInjectionReplies.TryMatch(request, Session, 1, frame, out var reply), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(reply!.ResultCode, Is.EqualTo(resultCode));
            Assert.That(reply.Succeeded, Is.EqualTo(resultCode == 0));
            Assert.That(reply.IsReservedResult, Is.EqualTo(resultCode >= 8));
            Assert.That(reply.KnownResult is null, Is.EqualTo(resultCode >= 8));
            Assert.That(reply.Request, Is.SameAs(request));
            Assert.That(reply.Evidence.SessionSequence, Is.EqualTo(23));
            Assert.That(reply.Evidence.HostMonotonicTicks, Is.EqualTo(12345));
        });
    }

    [TestCase(0), TestCase(254), TestCase(255)]
    public void FullSequenceByteIsRequiredForAReply(int sequence)
    {
        var request = BmsInjectionRequest.Set(0x0101, 3.7m, (byte)sequence);
        var data = Success.ToArray();data[7] = (byte)sequence;
        var frame = Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, data, 1, CanFrameDirection.Receive));
        Assert.That(BmsInjectionReplies.TryMatch(request, Session, 1, frame, out _), Is.True);
        data[7] = unchecked((byte)(sequence + 1));
        frame = Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, data, 1, CanFrameDirection.Receive));
        Assert.That(BmsInjectionReplies.TryMatch(request, Session, 1, frame, out _), Is.False);
    }

    [Test]
    public void MatchingStillRequiresAllValueBytesWhenTheReplyIsAnError()
    {
        var data = Success.ToArray();data[6] = 4;data[5] = 1;
        var frame = Envelope(CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, data, 1, CanFrameDirection.Receive));
        Assert.That(BmsInjectionReplies.TryMatch(Request(), Session, 1, frame, out _), Is.False);
    }

    [Test]
    public void RejectsMissingSourceIdentityAndInvalidChannelArguments()
    {
        Assert.Throws<ArgumentException>(() => BmsInjectionReplies.TryMatch(Request(), Guid.Empty, 1, Envelope(), out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionReplies.TryMatch(Request(), Session, -1, Envelope(), out _));
    }
}
