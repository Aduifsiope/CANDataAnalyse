namespace CanDataAnalyse.Devices.Injection;

internal sealed class BmsInjectionRunLease(BmsInjectionChannelState state, Guid id) : IDisposable
{
    internal BmsInjectionChannelState State { get; } = state;
    internal Guid Id { get; } = id;
    public void Dispose() => State.ReleaseOwner(Id);
}

// Session/channel lifetime, shared by all coordinators and direct session callers.
internal sealed class BmsInjectionChannelState
{
    private readonly object gate = new();
    private bool active;
    private byte nextSequence;
    private Guid? owner;
    private bool releasing;
    private int admissions;

    internal BmsInjectionRunLease? TryReserve()
    {
        lock (gate)
        {
            if (owner is not null || active || admissions != 0) return null;
            owner = Guid.NewGuid();
            return new(this, owner.Value);
        }
    }

    internal bool IsAuthorized(Guid? candidate)
    { lock (gate) return Authorized(candidate); }

    private bool Authorized(Guid? candidate) => !releasing && owner == candidate;

    internal bool TryAdmit(Guid? candidate, out IDisposable? admission)
    {
        lock (gate)
        {
            admission = null;
            if (!Authorized(candidate)) return false;
            admissions++;
            admission = new Admission(this);
            return true;
        }
    }

    public bool TryBegin(out byte sequence, Guid? candidate = null)
    {
        lock (gate)
        {
            sequence = nextSequence;
            if (active || !Authorized(candidate)) return false;
            active = true; nextSequence = unchecked((byte)(nextSequence + 1));
            return true;
        }
    }

    public void End()
    { lock (gate) { active = false; FinishRelease(); } }

    internal void ReleaseOwner(Guid id)
    {
        lock (gate)
        {
            if (owner != id) return;
            releasing = true; FinishRelease();
        }
    }

    private void FinishRelease()
    {
        if (releasing && !active && admissions == 0) { owner = null; releasing = false; }
    }

    private sealed class Admission(BmsInjectionChannelState state) : IDisposable
    {
        private BmsInjectionChannelState? remaining = state;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref remaining, null);
            if (current is null) return;
            lock (current.gate) { current.admissions--; current.FinishRelease(); }
        }
    }
}
