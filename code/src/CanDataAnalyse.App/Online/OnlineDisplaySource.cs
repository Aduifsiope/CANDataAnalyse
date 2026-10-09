using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Online;

internal sealed record OnlineDisplaySource(
    Guid SessionId,
    int ChannelIndex,
    long StartAfterSequence)
{
    public bool Accepts(OnlineCanFrame frame) =>
        frame.SessionId == SessionId &&
        frame.ChannelIndex == ChannelIndex &&
        frame.SessionSequence > StartAfterSequence;
}
