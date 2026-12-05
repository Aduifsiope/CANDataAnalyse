using System.Numerics;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;

namespace CanDataAnalyse.Devices.Session;

internal readonly record struct DeviceTimestampResolution(
    string? DomainId,
    long Epoch,
    double? RelativeTimeSeconds,
    double? ResolutionSeconds,
    CanSessionDiagnostic? Diagnostic,
    ulong? ZeroRawTimestamp,
    long WrapCount,
    bool DiscardFrame = false);

internal sealed class DeviceTimestampDomainTracker
{
    private readonly object _gate = new();
    private readonly CanDeviceTimestampCapability _capability;
    private readonly string _deviceInstanceId;
    private readonly BigInteger _modulus;
    private readonly Dictionary<string, DomainState> _domains = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedMissingTimestamps = new(StringComparer.Ordinal);

    public DeviceTimestampDomainTracker(
        string deviceInstanceId,
        CanDeviceTimestampCapability capability)
    {
        _deviceInstanceId = string.IsNullOrWhiteSpace(deviceInstanceId)
            ? throw new ArgumentException("A device instance id is required.", nameof(deviceInstanceId))
            : deviceInstanceId;
        _capability = capability ?? throw new ArgumentNullException(nameof(capability));
        _modulus = capability.IsAvailable
            ? capability.CounterModulus is { } explicitModulus
                ? new BigInteger(explicitModulus)
                : BigInteger.One << capability.CounterBitWidth
            : BigInteger.Zero;
    }

    public DeviceTimestampResolution Resolve(
        int channelIndex,
        CanFrameDirection direction,
        ulong? rawTimestamp,
        DateTimeOffset observedAt)
    {
        lock (_gate)
        {
            var directionAvailable = direction switch
            {
                CanFrameDirection.Receive => _capability.ReceiveTimestampAvailable,
                CanFrameDirection.Transmit => _capability.SendConfirmationTimestampAvailable,
                _ => false,
            };
            if (!directionAvailable)
            {
                return default;
            }

            var domainId = CreateDomainId(channelIndex);
            if (!_domains.TryGetValue(domainId, out var state))
            {
                state = new DomainState();
                _domains.Add(domainId, state);
            }

            if (rawTimestamp is null || !IsRawTimestampInRange(rawTimestamp.Value))
            {
                var diagnosticKey = $"{domainId}:{direction}";
                var diagnostic = _reportedMissingTimestamps.Add(diagnosticKey)
                    ? new CanSessionDiagnostic(
                        CanSessionDiagnosticCode.DeviceTimestampUnavailable,
                        rawTimestamp is null
                            ? $"The device did not provide a valid {direction} timestamp for {domainId}."
                            : $"The device timestamp {rawTimestamp.Value} is outside the declared counter range for {domainId}.",
                        observedAt)
                    : null;
                return new DeviceTimestampResolution(
                    domainId,
                    state.Epoch,
                    null,
                    _capability.SecondsPerTick,
                    diagnostic,
                    state.ZeroRawTimestamp,
                    state.WrapCount);
            }

            var extended = state.Resolve(
                channelIndex,
                rawTimestamp.Value,
                _modulus,
                out var continuityLost,
                out var discardFrame);
            if (discardFrame)
            {
                return new DeviceTimestampResolution(
                    domainId,
                    state.Epoch,
                    null,
                    _capability.SecondsPerTick,
                    new CanSessionDiagnostic(
                        CanSessionDiagnosticCode.DeviceTimestampContinuityLost,
                        $"The device timestamp moved backward without a counter wrap in {domainId}; the frame was discarded.",
                        observedAt),
                    state.ZeroRawTimestamp,
                    state.WrapCount,
                    true);
            }
            var relativeTicks = extended - state.AnchorExtended;
            // A delayed frame may belong to the wrap before the domain's latest frame.
            var frameWrapCount = (extended - rawTimestamp.Value) / _modulus;
            var relativeSeconds =
                (double)(relativeTicks * _capability.TickDurationNumerator) /
                _capability.TickDurationDenominator;
            return new DeviceTimestampResolution(
                domainId,
                state.Epoch,
                relativeSeconds,
                _capability.SecondsPerTick,
                continuityLost
                    ? new CanSessionDiagnostic(
                        CanSessionDiagnosticCode.DeviceTimestampContinuityLost,
                        $"The device timestamp changed discontinuously in {domainId}; a new time epoch was started.",
                        observedAt)
                    : null,
                state.ZeroRawTimestamp,
                (long)BigInteger.Clamp(frameWrapCount, long.MinValue, long.MaxValue));
        }
    }

    public void StartNewEpoch(int channelIndex)
    {
        lock (_gate)
        {
            if (!_capability.IsAvailable)
            {
                return;
            }

            if (_capability.Scope == CanDeviceTimestampScope.Device)
            {
                foreach (var state in _domains.Values)
                {
                    state.Reset();
                }

                return;
            }

            if (_domains.TryGetValue(CreateDomainId(channelIndex), out var channelState))
            {
                channelState.Reset();
            }
        }
    }

    public IReadOnlyList<CanDeviceTimeDomainSnapshot> GetSnapshots()
    {
        lock (_gate)
        {
            return _domains
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => item.Value.CreateSnapshot(
                    item.Key,
                    _capability.SecondsPerTick))
                .ToArray();
        }
    }

    private string CreateDomainId(int channelIndex) =>
        _capability.Scope == CanDeviceTimestampScope.Device
            ? $"{_deviceInstanceId}:device"
            : $"{_deviceInstanceId}:channel:{channelIndex}";

    private bool IsRawTimestampInRange(ulong rawTimestamp)
    {
        if (_capability.CounterModulus is { } modulus)
        {
            return rawTimestamp < modulus;
        }

        return _capability.CounterBitWidth == 64 ||
            rawTimestamp < (1UL << _capability.CounterBitWidth);
    }

    private sealed class DomainState
    {
        private BigInteger _wrapOffset;
        private bool _hasAnchor;
        private readonly Dictionary<int, ulong> _lastRawByChannel = new();

        public BigInteger AnchorExtended { get; private set; }

        public BigInteger LatestExtended { get; private set; }

        public long Epoch { get; private set; }

        public ulong? ZeroRawTimestamp { get; private set; }

        public long WrapCount { get; private set; }

        public bool ContinuityLost { get; private set; }

        public BigInteger Resolve(
            int channelIndex,
            ulong rawTimestamp,
            BigInteger modulus,
            out bool continuityLost,
            out bool discardFrame)
        {
            continuityLost = false;
            discardFrame = false;
            if (!_hasAnchor)
            {
                Initialize(rawTimestamp, channelIndex);
                return AnchorExtended;
            }

            if (_lastRawByChannel.TryGetValue(channelIndex, out var previousRaw))
            {
                var halfModulus = modulus / 2;
                var movedBackwardWithoutWrap = rawTimestamp < previousRaw &&
                    new BigInteger(previousRaw - rawTimestamp) <= halfModulus;
                var unexplainedForwardJump = rawTimestamp > previousRaw &&
                    new BigInteger(rawTimestamp - previousRaw) > halfModulus;
                if (movedBackwardWithoutWrap)
                {
                    discardFrame = true;
                    return LatestExtended;
                }
                if (unexplainedForwardJump)
                {
                    Epoch++;
                    Initialize(rawTimestamp, channelIndex);
                    ContinuityLost = true;
                    continuityLost = true;
                    return AnchorExtended;
                }
            }

            var baseCandidate = _wrapOffset + rawTimestamp;
            var candidates = new[]
            {
                baseCandidate - modulus,
                baseCandidate,
                baseCandidate + modulus,
            };
            var resolved = candidates
                .OrderBy(candidate => BigInteger.Abs(candidate - LatestExtended))
                .ThenBy(candidate => candidate < BigInteger.Zero)
                .First();

            if (resolved > LatestExtended)
            {
                LatestExtended = resolved;
                var nextWrapOffset = resolved - rawTimestamp;
                if (nextWrapOffset > _wrapOffset)
                {
                    var addedWraps = (nextWrapOffset - _wrapOffset) / modulus;
                    if (addedWraps > BigInteger.Zero)
                    {
                        WrapCount = addedWraps > long.MaxValue - WrapCount
                            ? long.MaxValue
                            : WrapCount + (long)addedWraps;
                    }
                }

                _wrapOffset = nextWrapOffset;
            }

            _lastRawByChannel[channelIndex] = rawTimestamp;

            return resolved;
        }

        public CanDeviceTimeDomainSnapshot CreateSnapshot(
            string domainId,
            double timestampResolutionSeconds) =>
            new(
                domainId,
                Epoch,
                ZeroRawTimestamp,
                WrapCount,
                !_hasAnchor
                    ? CanDeviceTimeDomainContinuity.AwaitingFirstTimestamp
                    : ContinuityLost
                        ? CanDeviceTimeDomainContinuity.ContinuityLost
                        : CanDeviceTimeDomainContinuity.Continuous,
                timestampResolutionSeconds);

        public void Reset()
        {
            Epoch++;
            _hasAnchor = false;
            AnchorExtended = BigInteger.Zero;
            LatestExtended = BigInteger.Zero;
            _wrapOffset = BigInteger.Zero;
            _lastRawByChannel.Clear();
            ZeroRawTimestamp = null;
            WrapCount = 0;
            ContinuityLost = false;
        }

        private void Initialize(ulong rawTimestamp, int channelIndex)
        {
            AnchorExtended = rawTimestamp;
            LatestExtended = rawTimestamp;
            ZeroRawTimestamp = rawTimestamp;
            _wrapOffset = BigInteger.Zero;
            WrapCount = 0;
            _lastRawByChannel.Clear();
            _lastRawByChannel[channelIndex] = rawTimestamp;
            _hasAnchor = true;
        }
    }
}
