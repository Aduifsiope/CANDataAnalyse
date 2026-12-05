namespace CanDataAnalyse.Devices.Injection;

public sealed class BmsInjectionManualStart
{
    private enum State { New, Consumed, Ready, Requested, Closed }
    private int state;
    private readonly TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsReady => Volatile.Read(ref state) == (int)State.Ready;

    public bool RequestStart()
    {
        if (Interlocked.CompareExchange(ref state, (int)State.Requested, (int)State.Ready) != (int)State.Ready)
            return false;
        start.TrySetResult();
        return true;
    }

    internal Task StartRequested => start.Task;
    internal bool TryConsume() =>
        Interlocked.CompareExchange(ref state, (int)State.Consumed, (int)State.New) == (int)State.New;
    internal void MarkReady() => Interlocked.CompareExchange(ref state, (int)State.Ready, (int)State.Consumed);
    internal void Close() => Interlocked.Exchange(ref state, (int)State.Closed);
}
