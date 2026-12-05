using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Tests.Virtual;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionResponseMonitorTests
{
    private static readonly string Hash = new('a', 64);
    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly OnlineAscV1TimestampCapability Capability = OnlineAscV1TimestampCapability.From(
        CanDeviceTimestampCapability.CreateCounter(true, false, 1, 10000, 32,
            CanDeviceTimestampScope.Channel, CanDeviceTimestampResetBehavior.ChannelStart));

    [TestCase(13999ul, BmsInjectionResponseState.Violation, "INJECTION_RESPONSE_TOO_EARLY")]
    [TestCase(14000ul, BmsInjectionResponseState.Passed, "INJECTION_RESPONSE_MATCHED")]
    [TestCase(15000ul, BmsInjectionResponseState.Passed, "INJECTION_RESPONSE_MATCHED")]
    [TestCase(16000ul, BmsInjectionResponseState.Passed, "INJECTION_RESPONSE_MATCHED")]
    [TestCase(16001ul, BmsInjectionResponseState.Violation, "INJECTION_RESPONSE_WINDOW_EXPIRED")]
    public void TimingToleranceChecksBothClosedBoundaries(ulong timestamp, BmsInjectionResponseState state, string code)
    {
        var rig = Create(timingTolerance: true, tolerance: 100);
        rig.Monitor.Accept(Frame(8, 9900, 0));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, timestamp, 1));
        var actual = rig.Monitor.Snapshot;
        Assert.That(actual.State, Is.EqualTo(state)); Assert.That(actual.Code, Is.EqualTo(code));
        Assert.That(actual.WindowStartSeconds, Is.EqualTo(1.4m));
        Assert.That(actual.ExpectedResponseSeconds, Is.EqualTo(1.5m));
        Assert.That(actual.DeadlineSeconds, Is.EqualTo(1.6m));
        Assert.That(actual.TimingToleranceMilliseconds, Is.EqualTo(100m));
    }

    [Test]
    public void ContinuousHoldWaitsPastTheInclusiveDeadlineAndKeepsClosingEvidence()
    {
        var rig = Create(requireHold: true, cycle: 100, validity: 200, responseLimit: 60000);
        rig.Monitor.Accept(Frame(10, 9900, 1));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        for (var i = 1; i <= 600; i++)
            rig.Monitor.Accept(Frame(20 + i, 10000ul + 1000ul * (ulong)i, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Pending));
        rig.Monitor.Accept(Frame(621, 610001, 0));
        var passed = rig.Monitor.Snapshot;
        Assert.That(passed.Code, Is.EqualTo("INJECTION_HOLD_COMPLETED"));
        Assert.That(passed.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(passed.Target!.Frame.SessionSequence, Is.EqualTo(620));
        Assert.That(passed.ObservationSeconds, Is.EqualTo(61m));
    }

    [TestCase(2060ul, 2060ul, 2060ul, true)]
    [TestCase(2200ul, 2200ul, 2200ul, true)]
    [TestCase(2210ul, 2200ul, 2210ul, true)]
    [TestCase(2210ul, 2210ul, 2210ul, false)]
    public void AutomaticHoldUsesConfiguredCadence(ulong first, ulong second, ulong third, bool passes)
    {
        var rig = Create(requireHold: true, automatic: true, cycle: 200, responseLimit: 850);
        rig.Monitor.Accept(Frame(10, 10000, 1));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(21, 10000ul + first, 1));
        rig.Monitor.Accept(Frame(22, 10000ul + first + second, 1));
        rig.Monitor.Accept(Frame(23, 10000ul + first + second + third, 1));
        rig.Monitor.Accept(Frame(24, 18000, 1));
        rig.Monitor.Accept(Frame(25, 18501, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(passes ? BmsInjectionResponseState.Passed : BmsInjectionResponseState.Indeterminate));
    }

    [TestCase(12000ul)]
    [TestCase(15000ul)]
    public void ContinuousHoldRejectsAnOppositeSampleIncludingAtTheDeadline(ulong time)
    {
        var rig = Create(requireHold: true);
        rig.Monitor.Accept(Frame(10, 9900, 1));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 11000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Pending));
        rig.Monitor.Accept(Frame(21, time, 0));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_HOLD_STATE_CHANGED"));
        Assert.That(rig.Monitor.Snapshot.Target!.Frame.SessionSequence, Is.EqualTo(21));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ContinuousHoldCannotPassWithMissingStartOrAnEarlierCoverageGap(bool missingStart)
    {
        var rig = Create(requireHold: true, cycle: 100, validity: 150);
        if (!missingStart) rig.Monitor.Accept(Frame(10, 9900, 1));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 11000, 1));
        if (missingStart) rig.Monitor.Accept(Frame(21, 12000, 1));
        rig.Monitor.Accept(Frame(22, 13000, 1));
        rig.Monitor.Accept(Frame(23, 14000, 1));
        rig.Monitor.Accept(Frame(24, 15000, 1));
        rig.Monitor.Accept(Frame(25, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_RESPONSE_COVERAGE_INCOMPLETE"));
    }

    [Test]
    public void AnEarlyMatchRemainsAViolationEvenAfterMatchingInsideTheWindow()
    {
        var rig = Create(timingTolerance: true, tolerance: 100);
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 11000, 1)); rig.Monitor.Accept(Frame(21, 15000, 1));
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_RESPONSE_TOO_EARLY"));
        Assert.That(rig.Monitor.Snapshot.Target!.Seconds, Is.EqualTo(1.1m));
    }

    [Test]
    public void BufferedPreConfirmationMatchesAreTooEarlyOnlyWhenToleranceIsEnabled()
    {
        var rig = Create(timingTolerance: true, tolerance: 100);
        rig.Monitor.Arm(); rig.Monitor.Accept(Frame(12, 10000, 1));
        rig.Monitor.Confirm(rig.Confirmation());
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_RESPONSE_TOO_EARLY"));
        Assert.That(rig.Monitor.Snapshot.ObservedBeforeConfirmation, Is.True);
    }

    [TestCase(100, 200, 0, 10000ul)]
    [TestCase(500, 0, 500, 15000ul)]
    public void LargeAndZeroToleranceUseExactNonnegativeWindows(double limit, double tolerance, double lower, ulong sample)
    {
        var rig = Create(responseLimit: limit, timingTolerance: true, tolerance: tolerance);
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation()); rig.Monitor.Accept(Frame(20, sample, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.WindowStartSeconds, Is.EqualTo(1m + (decimal)lower / 1000));
    }

    [TestCase(null, 200)]
    [TestCase(50d, 100)]
    public void AutomaticToleranceUsesTheMessageCycleNotDataValidity(double? cycle, double expectedTolerance)
    {
        var rig = Create(timingTolerance: true, cycle: cycle, validity: 3000);
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        Assert.That(rig.Monitor.Snapshot.TimingToleranceMilliseconds, Is.EqualTo((decimal)expectedTolerance));
    }

    [Test]
    public void A202Point7MillisecondGapAndNormalRecoveryDoNotPoisonTheFinalResponseResult()
    {
        var rig = Create(cycle: 200, validity: 200, responseLimit: 1000);
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        var timestamps = new ulong[] { 12027, 14027, 16027, 18027, 20000 };
        for (var i = 0; i < timestamps.Length; i++) rig.Monitor.Accept(Frame(20 + i, timestamps[i]));
        rig.Monitor.Accept(Frame(30, 20001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
        Assert.That(rig.Monitor.Snapshot.DataAvailability!.IsInsufficient, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ThreeSlowIntervalsAreInsufficientUntilANormalIntervalResetsThem(bool recover)
    {
        var rig = Create(cycle: 200, responseLimit: 1000);
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        for (var i = 1; i <= 3; i++)
        {
            rig.Monitor.Accept(Frame(20 + i, (ulong)(10000 + 2210 * i)));
            Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Pending));
            Assert.That(rig.Monitor.Snapshot.DataAvailability!.ConsecutiveExceededIntervals, Is.EqualTo(i));
        }
        if (recover) { rig.Monitor.Accept(Frame(25, 18600)); rig.Monitor.Accept(Frame(26, 20000)); }
        rig.Monitor.Accept(Frame(30, 20001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(recover ? BmsInjectionResponseState.Violation : BmsInjectionResponseState.Indeterminate));
    }

    [Test]
    public void AnActualInWindowResponsePassesEvenWhenEarlierCadenceWasInsufficient()
    {
        var rig = Create(cycle: 200, responseLimit: 1000);
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(21, 12210)); rig.Monitor.Accept(Frame(22, 14420)); rig.Monitor.Accept(Frame(23, 16630, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.Target!.Seconds, Is.EqualTo(1.663m));
    }

    [Test]
    public void OtherIdsDoNotResetSilenceAndTheConfiguredThresholdIsFrozen()
    {
        var rig = Create(cycle: 200, responseLimit: 700, availability: new() { AllowedPeriodDeviationPercent = 20, ConsecutiveExceededIntervals = 2 });
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 12401, unrelated: true)); rig.Monitor.Accept(Frame(21, 14401, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.DataAvailability!.ConsecutiveExceededIntervals, Is.EqualTo(2));
        Assert.That(rig.Monitor.Snapshot.DataAvailability.IsInsufficient, Is.True);
        rig.Monitor.Accept(Frame(22, 17001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
    }

    [Test]
    public void AnInterruptedObservationStillRetainsAnAlreadyReceivedConfirmation()
    {
        var rig = Create();
        rig.Monitor.Arm();
        var confirmation = rig.Confirmation() with { Outcome = BmsInjectionOutcome.Canceled };
        rig.Monitor.Interrupt("INJECTION_TRANSMISSION_STOPPED");
        rig.Monitor.Confirm(confirmation);
        Assert.That(rig.Monitor.Snapshot.ConfirmationSeconds, Is.EqualTo(1m));
        Assert.That(rig.Monitor.Snapshot.ConfirmationEvidence, Is.SameAs(confirmation.Reply!.Evidence));
        Assert.That(rig.Monitor.Snapshot.ContextError, Is.EqualTo("INJECTION_TRANSMISSION_STOPPED"));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
    }

    [Test]
    public void ResponseStartsAtTheAssociatedSuccessReplyAndUsesPhysicalValues()
    {
        var rig = Create(expected: 13, factor: 2, offset: 3);
        rig.Monitor.Arm();
        rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 11000, 5));
        var result = rig.Monitor.Snapshot;
        Assert.Multiple(() =>
        {
            Assert.That(result.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(result.ConfirmationSeconds, Is.EqualTo(1m));
            Assert.That(result.DeadlineSeconds, Is.EqualTo(1.5m));
            Assert.That(result.ResponseMilliseconds, Is.EqualTo(100m));
            Assert.That(result.Target!.NumericValue, Is.EqualTo(13m));
            Assert.That(result.Target.RawValue, Is.EqualTo(5));
            Assert.That(result.Target.Frame.SessionSequence, Is.EqualTo(20));
        });
    }

    [Test]
    public void BusinessResponseBeforeTheReplyIsRetainedButCannotPassBeforeConfirmation()
    {
        var rig = Create();
        rig.Monitor.Arm();
        rig.Monitor.Accept(Frame(11, 9900, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.AwaitingConfirmation));
        rig.Monitor.Confirm(rig.Confirmation());
        Assert.Multiple(() =>
        {
            Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(rig.Monitor.Snapshot.ObservedBeforeConfirmation, Is.True);
            Assert.That(rig.Monitor.Snapshot.ObservationSeconds, Is.EqualTo(0.99m));
            Assert.That(rig.Monitor.Snapshot.ResponseMilliseconds, Is.Null, "Do not fabricate a negative or zero latency.");
        });
    }

    [TestCase(99, 101)]
    [TestCase(100, 101)]
    [TestCase(101, 99)]
    public void APreSubmissionSampleCannotBecomeTheResponse(long capture, long ticks)
    {
        var rig = Create();
        rig.Monitor.Arm();
        rig.Monitor.Accept(Frame(11, 9900, 1) with { HostCaptureSequence = capture, HostMonotonicTicks = ticks });
        rig.Monitor.Confirm(rig.Confirmation());
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Pending));
        rig.Monitor.Accept(Frame(20, 11000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
    }

    [Test]
    public void AnOldMatchingValueBeforeArmingIsNotAResponse()
    {
        var rig = Create();
        rig.Monitor.Accept(Frame(1, 9000, 1));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
    }

    [Test]
    public void TheDeadlineIncludesEverySampleAtThatTimestamp()
    {
        var rig = Create();
        rig.Monitor.Accept(Frame(1, 9000));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 15000));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Pending));
        rig.Monitor.Accept(Frame(21, 15000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.ResponseMilliseconds, Is.EqualTo(500m));
    }

    [Test]
    public void TheFirstLateMatchingSampleCannotTurnATimeoutIntoSuccess()
    {
        var rig = Create();
        rig.Monitor.Accept(Frame(1, 9000));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 15001, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_RESPONSE_DEADLINE_EXCEEDED"));
    }

    [TestCase(0d, 10000ul)]
    [TestCase(0.1d, 10001ul)]
    [TestCase(500d, 15000ul)]
    public void ZeroAndSingleDeviceTickResponseLimitsRetainTheirClosedEndpoint(double limit, ulong end)
    {
        var rig = Create(responseLimit: limit); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, end, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.ResponseMilliseconds, Is.EqualTo((decimal)limit));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MissingOrExpiredCoverageCannotBeReportedAsABmsViolation(bool oldSample)
    {
        var rig = Create(validity: 100, cycle: null);
        if (oldSample) rig.Monitor.Accept(Frame(1, 9000));
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_RESPONSE_COVERAGE_INCOMPLETE"));
    }

    [Test]
    public void EarlierUnknownCoverageDoesNotDiscardAnActualOnTimeResponse()
    {
        var rig = Create(validity: 0);
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 14999, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
    }

    [Test]
    public void WaitingForConfirmationDoesNotShiftTheWindowToTheConsumerTime()
    {
        var rig = Create();
        rig.Monitor.Accept(Frame(1, 9000)); rig.Monitor.Arm();
        rig.Monitor.Accept(Frame(11, 14999, 1));
        rig.Monitor.Accept(Frame(12, 17000, unrelated: true));
        rig.Monitor.Confirm(rig.Confirmation(sequence: 10));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.ResponseMilliseconds, Is.EqualTo(499.9m));
    }

    [TestCase("session", "INJECTION_SOURCE_CHANGED")]
    [TestCase("adapter", "INJECTION_SOURCE_CHANGED")]
    [TestCase("device", "INJECTION_SOURCE_CHANGED")]
    [TestCase("domain", "INJECTION_TIMELINE_CHANGED")]
    [TestCase("epoch", "INJECTION_TIMELINE_CHANGED")]
    [TestCase("sequence", "INJECTION_SEQUENCE_INVALID")]
    [TestCase("time", "INJECTION_TIME_REGRESSION")]
    [TestCase("missing", "INJECTION_DEVICE_TIME_MISSING")]
    public void SourceOrTimeErrorsLatchAndCannotBeRecoveredByLaterGoodData(string kind, string code)
    {
        var rig = Create();
        rig.Monitor.Accept(Frame(1, 9000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        var frame = Frame(20, 11000, 1);
        frame = kind switch
        {
            "session" => frame with { SessionId = Guid.NewGuid() },
            "adapter" => frame with { AdapterType = "other" },
            "device" => frame with { DeviceInstanceId = "other" },
            "domain" => frame with { DeviceTimeDomainId = "other" },
            "epoch" => frame with { DeviceTimeEpoch = 1 },
            "sequence" => frame with { SessionSequence = 1 },
            "time" => Frame(20, 8999, 1),
            _ => frame with { DeviceTimestampRaw = null }
        };
        rig.Monitor.Accept(frame);
        rig.Monitor.Accept(Frame(21, 12000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.ContextError, Is.EqualTo(code));
        Assert.That(rig.Monitor.Snapshot.ContextEvidence, Is.SameAs(frame));
    }

    [Test]
    public void ACompletedBusinessResultStaysFixedButLaterSourceFaultStillStopsTheContext()
    {
        var rig = Create(); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 11000, 1));
        rig.Monitor.Accept(Frame(21, 12000) with { DeviceTimeEpoch = 1 });
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.ContextError, Is.EqualTo("INJECTION_TIMELINE_CHANGED"));
    }

    [Test]
    public void OtherChannelsAndTransmitFramesCannotSupplyOrExpireTheResponse()
    {
        var rig = Create(); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 20000, 1) with { ChannelIndex = 1 });
        rig.Monitor.Accept(Frame(21, 20000, 1) with { Direction = CanFrameDirection.Transmit });
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Pending));
    }

    [Test]
    public void CandidateOverflowIsExplicitInsteadOfSilentlyEvictingEvidence()
    {
        var rig = Create(capacity: 2); rig.Monitor.Arm();
        rig.Monitor.Accept(Frame(11, 9900)); rig.Monitor.Accept(Frame(12, 9901)); rig.Monitor.Accept(Frame(13, 9902, 1));
        rig.Monitor.Confirm(rig.Confirmation(sequence: 14));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.ContextError, Is.EqualTo("INJECTION_RESPONSE_BUFFER_OVERFLOW"));
    }

    [Test]
    public void AReplyForAnotherStepCannotStartThisResponseWindow()
    {
        var rig = Create(); rig.Monitor.Arm();
        var result = rig.Confirmation();
        rig.Monitor.Confirm(result with { Request = BmsInjectionRequest.Set(0x0101, 3.6m, 5) });
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.ContextError, Is.EqualTo("INJECTION_CONFIRMATION_INVALID"));
    }

    [Test]
    public void InterruptedObservationIsNotADeviceTimeoutAndCannotResume()
    {
        var rig = Create(); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Interrupt("INJECTION_STOPPED");
        rig.Monitor.Accept(Frame(20, 11000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.Code, Is.EqualTo("INJECTION_STOPPED"));
    }

    [Test]
    public void EqualDeviceCountsStillDistinguishABusinessFramePublishedBeforeTheAck()
    {
        var rig = Create(); rig.Monitor.Arm();
        rig.Monitor.Accept(Frame(11, 10000, 1));
        rig.Monitor.Confirm(rig.Confirmation());
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.ObservedBeforeConfirmation, Is.True);
        Assert.That(rig.Monitor.Snapshot.ResponseMilliseconds, Is.Null);
    }

    [Test]
    public void AResponseAfterTheAckAtTheSameDeviceCountHasZeroLatency()
    {
        var rig = Create(); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 10000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(rig.Monitor.Snapshot.ObservedBeforeConfirmation, Is.False);
        Assert.That(rig.Monitor.Snapshot.ResponseMilliseconds, Is.Zero);
    }

    [Test]
    public void FreshNormalSamplesCoverTheWindowUsingAutomaticFallbackValidity()
    {
        var rig = Create(automatic: true, cycle: null);
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        for (var i = 0; i < 5; i++) rig.Monitor.Accept(Frame(20 + i, (ulong)(11000 + i * 1000)));
        rig.Monitor.Accept(Frame(30, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
        Assert.That(rig.Monitor.Snapshot.Target!.DataValidity.Source, Is.EqualTo(TestDataValiditySource.Fallback100Milliseconds));
    }

    [Test]
    public void AGapInTheMiddleDoesNotStayUnknownAfterNormalSamplesResume()
    {
        var rig = Create(validity: 100, cycle: 100);
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 14000)); rig.Monitor.Accept(Frame(21, 15000));
        rig.Monitor.Accept(Frame(22, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
    }

    [Test]
    public void ZeroValidityDoesNotTurnAResponseCheckIntoAContinuousHoldCheck()
    {
        var rig = Create(validity: 0, cycle: 100);
        rig.Monitor.Accept(Frame(1, 10000)); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        for (var i = 1; i <= 5; i++) rig.Monitor.Accept(Frame(20 + i, (ulong)(10000 + i * 1000)));
        rig.Monitor.Accept(Frame(30, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Violation));
    }

    [Test]
    public void AnInvalidPayloadCreatesUnknownCoverageRatherThanAFalseNormalValue()
    {
        var rig = Create(); rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation());
        rig.Monitor.Accept(Frame(20, 10000) with
        { Frame = CanFrame.CreateClassicDataFrame(1, 0x100, CanFrameFormat.Standard, [], 0, CanFrameDirection.Receive) });
        rig.Monitor.Accept(Frame(21, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.Target!.InvalidReason, Is.EqualTo("DECODE_INVALID"));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void SameCountRecoveryCannotEraseInvalidCoverageButAnActualResponseCanStillPass(bool delayedConfirmation, bool laterResponse)
    {
        var rig = Create(); rig.Monitor.Accept(Frame(1, 9000)); rig.Monitor.Arm();
        if (!delayedConfirmation) rig.Monitor.Confirm(rig.Confirmation());
        var invalid = Frame(20, 12000) with
        { Frame = CanFrame.CreateClassicDataFrame(1.2, 0x100, CanFrameFormat.Standard, [], 0, CanFrameDirection.Receive) };
        rig.Monitor.Accept(invalid);
        rig.Monitor.Accept(Frame(21, 12000, laterResponse ? (byte)1 : (byte)0));
        rig.Monitor.Accept(Frame(22, 15001, unrelated: true));
        if (delayedConfirmation) rig.Monitor.Confirm(rig.Confirmation());
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(laterResponse
            ? BmsInjectionResponseState.Passed : BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Monitor.Snapshot.FirstInvalidTarget!.Frame, Is.SameAs(invalid));
    }

    [TestCase(12)]
    [TestCase(16)]
    public void RecoveryAtTheAckCountUsesOriginalSequenceToDecideWhetherUnknownStateEnteredTheWindow(
        long recoverySequence)
    {
        var rig = Create(); rig.Monitor.Accept(Frame(1, 9000)); rig.Monitor.Arm();
        var invalid = Frame(11, 10000) with
        { Frame = CanFrame.CreateClassicDataFrame(1, 0x100, CanFrameFormat.Standard, [], 0, CanFrameDirection.Receive) };
        rig.Monitor.Accept(invalid); rig.Monitor.Accept(Frame(recoverySequence, 10000));
        rig.Monitor.Confirm(rig.Confirmation(sequence: 15));
        rig.Monitor.Accept(Frame(20, 15001, unrelated: true));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(recoverySequence < 15
            ? BmsInjectionResponseState.Violation : BmsInjectionResponseState.Indeterminate));
        if (recoverySequence < 15) Assert.That(rig.Monitor.Snapshot.FirstInvalidTarget, Is.Null);
        else Assert.That(rig.Monitor.Snapshot.FirstInvalidTarget!.Frame, Is.SameAs(invalid));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FrozenParameterAndEnumComparisonsUseTheSameRulesAsPassiveTesting(bool enumeration)
    {
        var rig = Create(parameter: !enumeration, enumeration: enumeration);
        rig.Monitor.Arm(); rig.Monitor.Confirm(rig.Confirmation()); rig.Monitor.Accept(Frame(20, 11000, 1));
        Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AnIndependentConsumerObservesBusinessFramesWhileTheActualSdkSendIsStillWaiting(bool sameDeviceCount)
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var device = (await manager.EnumerateAsync()).Single();
        var session = (await manager.OpenAsync(device)).Session!;
        Assert.That((await session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(0))).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(0)).Succeeded, Is.True);
        await using var transmitter = new OnlineCanTransmitCoordinator(session, null);
        var rig = Create(session: session);
        using var subscription = session.Frames.Subscribe("injection-response", 32, OnlineFrameDeliveryClass.Complete,
            new(0, CanFrameDirection.Receive));
        using var releaseSdk = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var observedBusiness = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = Task.Run(async () =>
        {
            await foreach (var frame in subscription.Reader.ReadAllAsync(timeout.Token))
            {
                rig.Monitor.Accept(frame);
                if (frame.Frame.Id == 0x100) observedBusiness.TrySetResult();
            }
        });
        scenario.SendSubmitted = (request, _) =>
        {
            scenario.Clock.Advance(TimeSpan.FromMilliseconds(100));
            var bytes = request.Frame.Data.ToArray(); bytes[6] = 0;
            scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, [1, 0, 0, 0, 0, 0, 0, 0]).WithDeviceTimestamp(sameDeviceCount ? 100ul : 50ul),
             CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(100)]);
            if (!releaseSdk.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
        };
        rig.Monitor.Arm();
        var operation = transmitter.GetBmsInjectionClient(0).SetAsync(0x0101, 2m, timeout.Token).AsTask();
        try
        {
            try
            {
                await observedBusiness.Task.WaitAsync(timeout.Token);
                Assert.That(operation.IsCompleted, Is.False, "The receive consumer must not wait for SDK completion.");
                Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.AwaitingConfirmation));
            }
            finally { releaseSdk.Set(); }
            var confirmation = await operation.WaitAsync(timeout.Token);
            Assert.That(confirmation.Succeeded, Is.True);
            rig.Monitor.Confirm(confirmation);
            Assert.That(rig.Monitor.Snapshot.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(rig.Monitor.Snapshot.ObservedBeforeConfirmation, Is.True);
            Assert.That(scenario.SendCallCount, Is.EqualTo(1), "No retry, restore or cancellation injection is implicit.");
            Assert.That(subscription.RejectedCount, Is.Zero);
        }
        finally
        {
            releaseSdk.Set();
            await operation.WaitAsync(timeout.Token);
            subscription.Dispose();
            await consumer.WaitAsync(timeout.Token);
        }
    }

    private sealed record Rig(BmsInjectionResponseMonitor Monitor, BmsInjectionRequest Request)
    {
        public BmsInjectionExecutionResult Confirmation(long sequence = 15)
        {
            var bytes = Request.Frame.Data.ToArray(); bytes[6] = 0;
            var ack = Frame(sequence, 10000, unrelated: true) with
            { HostCaptureSequence = 105, HostMonotonicTicks = 105,
                Frame = CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended,
                bytes, 0, CanFrameDirection.Receive) };
            return new(BmsInjectionOutcome.Confirmed, Request, new HostTimeSample(DateTimeOffset.UnixEpoch, 100, 100),
                new BmsInjectionReply(Request, 0, ack));
        }
    }

    // Window/identity tests use a declared one-second period; cadence tests supply their own cycle.
    private static Rig Create(double expected = 1, double factor = 1, double offset = 0, double validity = 1000, int capacity = 4096,
        bool automatic = false, bool parameter = false, bool enumeration = false, OnlineCanSession? session = null,
        double responseLimit = 500, bool timingTolerance = false, double? tolerance = null, double? cycle = 1000,
        TestInjectionDataAvailability? availability = null, bool requireHold = false)
    {
        var signal = new CanSignalDefinition("Fault", 0, 8, SignalByteOrder.Intel, false, factor, offset, 0, 255, "", [],
            enumeration ? [new(0, "Normal"), new(1, "Fault")] : []);
        var database = new CanDatabase([new(0x100, CanFrameFormat.Standard, "Faults", 8, "BMS", [signal],
            CycleTime: cycle is { } milliseconds ? new(milliseconds, CanMessageCycleSource.MessageAssignment) : null)]);
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        var item = new TestInjectionDefinition
        {
            Name = "Fault response", Steps = [step], Response = new() { TriggerStepId = step.Id,
                ResponseMilliseconds = TestOperand.Numeric(responseLimit), UseTimingTolerance = timingTolerance,
                RequireContinuousHold = requireHold,
                TimingToleranceMilliseconds = tolerance, Target = new() { Signal = new(0x100,
                    CanFrameFormat.Standard, null, "Faults", "Fault", ""), Value = enumeration ? TestOperand.Enum(1, "Fault") :
                        parameter ? TestOperand.Reference("Expected") : TestOperand.Numeric(expected),
                    DataValidity = automatic ? new() : new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = validity } } }
        };
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Response boundaries", Dbc = new("bms.dbc", Hash),
            Parameters = parameter ? [new() { Name = "Expected", DefaultValue = TestOperand.Numeric(expected) }] : [],
            InjectionSuite = new() { Tests = [item], DataAvailability = availability ?? new() } };
        var preflight = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(preflight.Issues, Is.Empty);
        return new(new(preflight.Plan!, item.Id, session?.SessionId ?? SessionId, session?.Device.AdapterType ?? "virtual",
                session?.Device.DeviceInstanceId ?? "bms", 0,
                session is null ? Capability : OnlineAscV1TimestampCapability.From(session.Device.Capabilities.DeviceTimestamp), capacity),
            BmsInjectionRequest.Set(0x0101, 2m, 5));
    }

    private static OnlineCanFrame Frame(long sequence, ulong raw, byte value = 0, bool unrelated = false)
    {
        var seconds = raw / 10000d;
        return new(SessionId, "virtual", "bms", 0, CanFrameDirection.Receive, DateTimeOffset.UnixEpoch,
            sequence * 10, raw, "channel-0", 0, seconds, 0.0001, sequence, 0, sequence,
            CanFrame.CreateClassicDataFrame(seconds, unrelated ? 0x200u : 0x100u, CanFrameFormat.Standard,
                [value, 0, 0, 0, 0, 0, 0, 0], 0, CanFrameDirection.Receive), 0, HostCaptureSequence: sequence * 10);
    }
}
