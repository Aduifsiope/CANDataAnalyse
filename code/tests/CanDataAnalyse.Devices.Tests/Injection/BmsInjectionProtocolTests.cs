using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionProtocolTests
{
    [Test]
    public void EncodesThePublishedCellVoltageExampleExactly()
    {
        var request = BmsInjectionRequest.Set(0x0101, 3.700m, 0);

        Assert.Multiple(() =>
        {
            Assert.That(request.Frame.Id, Is.EqualTo(0x18FF7AE5u));
            Assert.That(request.Frame.Protocol, Is.EqualTo(CanProtocolType.ClassicCan));
            Assert.That(request.Frame.Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(request.Frame.DlcCode, Is.EqualTo(8));
            Assert.That(request.Frame.Data, Is.EqualTo(new byte[] { 0x01, 0x01, 0x74, 0x0E, 0, 0, 0, 0 }));
        });
    }

    [Test]
    public void CancelSuccessMatchesEvenThoughReplyResultDiffersFromRequestOperation()
    {
        var session = Guid.NewGuid();
        var request = BmsInjectionRequest.Cancel(0x0101, 1);
        var frame = Reply(session, new byte[] { 1, 1, 0, 0, 0, 0, 0, 1 });

        var matched = BmsInjectionReplies.TryMatch(request, session, 1, frame, out var reply);

        Assert.Multiple(() =>
        {
            Assert.That(request.Frame.Data[6], Is.EqualTo(1));
            Assert.That(matched, Is.True);
            Assert.That(reply!.Succeeded, Is.True);
            Assert.That(reply.Evidence, Is.SameAs(frame));
        });
    }

    private static OnlineCanFrame Reply(Guid session, byte[] bytes)
    {
        var payload = CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
            CanFrameFormat.Extended, bytes).ToCoreFrame(1, 1, CanFrameDirection.Receive);
        return new(session, "virtual", "test-device", 1, CanFrameDirection.Receive,
            DateTimeOffset.UnixEpoch, 1000, 1000, "test-domain", 0, 1, 0.001, 1, 0, 1, payload);
    }
}
