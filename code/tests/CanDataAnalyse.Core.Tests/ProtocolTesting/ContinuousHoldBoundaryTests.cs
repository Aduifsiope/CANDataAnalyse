using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ContinuousHoldBoundaryTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task B27_PassesOnlyAfterTheEntireConfiguredDuration()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_COMPLETED"));
        Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results[0].DeadlineSeconds, Is.EqualTo(1.02m));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [Test]
    public async Task B27_BadSampleImmediatelyFailsAndRecoveryStartsANewInstance()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.012 1 100 Rx d 1 00\n1.013 1 100 Rx d 1 01\n1.033 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results[0].ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_MISMATCHED"));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.012m));
        Assert.That(results[0].Target!.NumericValue, Is.Zero);
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results[1].InstanceNumber, Is.EqualTo(2));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.013m));
        Assert.That(results[1].ObservationSeconds, Is.EqualTo(1.033m));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        Assert.That(summary.Rules.Single().Violations, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().ShortPulseCount, Is.Zero);
    }

    [Test]
    public async Task B27_ExpiredDataCannotBeRepairedByALaterGoodSample()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.1000001 1 100 Rx d 1 01\n1.12 CAN 1 Status: active",
            r => r with { ContinuousMilliseconds = TestOperand.Numeric(120) });
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results[0].ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_DATA_EXPIRED"));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.1m));
        Assert.That(results[0].EvidenceGapSeconds, Is.EqualTo(1.1m));
        Assert.That(results[0].EvidenceGapSource!.FirstLine, Is.EqualTo(6));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [TestCase("1.0199999", ProtocolAssertionVerdict.Violation, "1.0199999", 6, TestName = "B27_BadValueBeforeEndpoint")]
    [TestCase("1.0200000", ProtocolAssertionVerdict.Violation, "1.02", 6, TestName = "B27_BadValueExactlyAtEndpoint")]
    [TestCase("1.0200001", ProtocolAssertionVerdict.Pass, "1.02", 5, TestName = "B27_BadValueAfterEndpoint")]
    public async Task EndpointIncludesItsRealSamples(string time, ProtocolAssertionVerdict verdict, string end, int line)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{time} 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(decimal.Parse(end, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(line));
        Assert.That(results[0].InitialTarget!.Source.FirstLine, Is.EqualTo(5));
    }

    [Test]
    public async Task B27_AllEndpointRecordsAreCheckedBeforePassing()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active\n1.02 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(8));
        Assert.That(results[0].CompletionSource!.FirstLine, Is.EqualTo(8));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.02m));
    }

    [Test]
    public async Task B27_GoodValueLaterAtTheSameEndpointCannotEraseFailure()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSource.FirstLine, Is.EqualTo(7));
        Assert.That(results[1].ObservationSeconds, Is.EqualTo(1.04m));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
    }

    [Test]
    public async Task B27_PersistentGoodStateDoesNotStartMoreChecksAfterPassing()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 01\n1.04 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(6));
    }

    [Test]
    public async Task B27_NewEntryAfterPassingStartsAnotherCompleteCheck()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active\n1.03 1 100 Rx d 1 00\n1.04 1 100 Rx d 1 01\n1.06 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results.Select(r => r.Verdict), Is.All.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Select(r => r.TriggerSeconds), Is.EqualTo(new[] { 1m, 1.04m }));
        Assert.That(results.Select(r => r.ObservationSeconds), Is.EqualTo(new[] { 1.02m, 1.06m }));
        Assert.That(summary.Rules.Single().Passed, Is.EqualTo(2));
    }

    [TestCase("1.0199999", ProtocolAssertionVerdict.Indeterminate, "CONTINUOUS_HOLD_INPUT_ENDED", TestName = "B27_InputEndsBeforeDuration")]
    [TestCase("1.0200000", ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", TestName = "B27_InputEndsExactlyAtDuration")]
    [TestCase("1.0200001", ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", TestName = "B27_InputEndsAfterDuration")]
    public async Task InputMustCoverTheEntireDuration(string end, ProtocolAssertionVerdict verdict, string reason)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{end} CAN 1 Status: active");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 1.02m : 1.0199999m));
    }

    [TestCase("1.0999999", ProtocolAssertionVerdict.Pass, TestName = "B27_RefreshBeforeValidityBoundary")]
    [TestCase("1.1000000", ProtocolAssertionVerdict.Pass, TestName = "B27_RefreshExactlyAtValidityBoundary")]
    [TestCase("1.1000001", ProtocolAssertionVerdict.Indeterminate, TestName = "B27_RefreshAfterValidityBoundary")]
    public async Task RefreshMustNotBridgeAnUnknownInterval(string refresh, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{refresh} 1 100 Rx d 1 01\n1.12 CAN 1 Status: active",
            r => r with { ContinuousMilliseconds = TestOperand.Numeric(120) });
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 1.12m : 1.1m));
    }

    [TestCase(99.9999, ProtocolAssertionVerdict.Pass, TestName = "B27_DurationBelowValidity")]
    [TestCase(100, ProtocolAssertionVerdict.Pass, TestName = "B27_DurationEqualsValidity")]
    [TestCase(100.0001, ProtocolAssertionVerdict.Indeterminate, TestName = "B27_DurationExceedsValidity")]
    public async Task ValidityIsCheckedAtTheDeadlineNotAtTheLaterObservation(double duration, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.2 CAN 1 Status: active",
            r => r with { ContinuousMilliseconds = TestOperand.Numeric(duration) });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(duration < 100 ? 1.0999999m : 1.1m));
    }

    [Test]
    public async Task B27_InvalidTargetImmediatelyEndsTheCheckWithoutRearming()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 0\n1.015 1 100 Rx d 1 01\n1.04 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results[0].ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_TARGET_INVALID"));
        Assert.That(results[0].Target!.InvalidReason, Is.EqualTo("DECODE_INVALID"));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
    }

    [Test]
    public async Task B27_NewEntryAfterUnknownCanStartAnotherCheck()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.1000001 CAN 1 Status: active\n1.11 1 100 Rx d 1 00\n1.12 1 100 Rx d 1 01\n1.22 1 100 Rx d 1 01\n1.24 CAN 1 Status: active",
            r => r with { ContinuousMilliseconds = TestOperand.Numeric(120) });
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.12m));
        Assert.That(results[1].ObservationSeconds, Is.EqualTo(1.24m));
    }

    [TestCase(null, ProtocolAssertionVerdict.Indeterminate, "TARGET_NO_SAMPLE", TestName = "B27_TargetMissingAtStart")]
    [TestCase("00", ProtocolAssertionVerdict.Violation, "CONTINUOUS_HOLD_MISMATCHED", TestName = "B27_TargetBadAtStart")]
    public async Task InitialTargetMustAlreadyBeUsableAndMatching(string? initial, ProtocolAssertionVerdict verdict, string reason)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n" + (initial is null ? "" : $"0.995 1 101 Rx d 1 {initial}\n") +
            "1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active", SeparateTarget);
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[0].ReasonCode, Is.EqualTo(reason));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1m));
    }

    [Test]
    public async Task B27_ExpiredInitialTargetIsNotTreatedAsMatching()
    {
        var input = await CreateInput("0.89 1 101 Rx d 1 01\n0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01", SeparateTarget);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("DATA_EXPIRED"));
        Assert.That(results.Single().InitialTarget!.AgeMilliseconds, Is.EqualTo(110m));
        Assert.That(results.Single().InitialTarget!.Source.FirstLine, Is.EqualTo(4));
    }

    [Test]
    public async Task B27_SeparateTriggerExitDoesNotChangeTheTargetCheck()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 CAN 1 Status: active", SeparateTarget);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [Test]
    public async Task B27_TargetMismatchAfterTriggerExitStillFailsAtTheTargetFrame()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.005 1 100 Rx d 1 00\n1.01 1 101 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 CAN 1 Status: active", SeparateTarget);
        var (_, results) = await Run(input);
        var result = results.Single();
        Assert.That(result.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(result.ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_MISMATCHED"));
        Assert.That(result.TriggerSeconds, Is.EqualTo(1m));
        Assert.That(result.ObservationSeconds, Is.EqualTo(1.01m), "A exiting at 1.005 s must not end the target check.");
        Assert.That(result.Target!.Source.FirstLine, Is.EqualTo(8));
    }

    [Test]
    public async Task B27_SeparateTargetBadValueFailsAtItsOwnSourceRecord()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 CAN 1 Status: active", SeparateTarget);
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(7));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.01m));
    }

    [TestCase(null, ProtocolAssertionVerdict.Indeterminate, "PRECONDITION_UNKNOWN", TestName = "B27_PreconditionUnknown")]
    [TestCase("00", ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", TestName = "B27_PreconditionFalse")]
    public async Task PreconditionsAreStillEvaluatedAtTheOriginalTrigger(string? value, ProtocolAssertionVerdict verdict, string reason)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n" + (value is null ? "" : $"0.995 1 102 Rx d 1 {value}\n") +
            "1.0 1 100 Rx d 1 01\n1.01 1 102 Rx d 1 01\n1.02 CAN 1 Status: active",
            r => r with { Preconditions = [new() { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1) }] });
        var (summary, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1m));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [TestCase(TestInitialConditionHandling.RequireExitThenEntry, 0, TestName = "B27_InitiallyTrueDoesNotTriggerByDefault")]
    [TestCase(TestInitialConditionHandling.TriggerIfAlreadyTrue, 1, TestName = "B27_InitiallyTrueCanExplicitlyTrigger")]
    public async Task InitialHandlingIsExplicit(TestInitialConditionHandling initial, int count)
    {
        var input = await CreateInput("1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active", r => r with { InitialCondition = initial });
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(count));
        Assert.That(summary.Rules.Single().State, Is.EqualTo(count == 0 ? ProtocolRuleState.NotTriggered : ProtocolRuleState.Completed));
    }

    [Test]
    public async Task B27_CancelClosesOnlyThePendingInstance()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active");
        var checking = input.Definition.Rules.Single();
        var notifier = checking with { Id = Guid.NewGuid(), Name = "Immediate cancellation notifier", AssertionMode = TestAssertionMode.ImmediateState, ContinuousMilliseconds = null };
        input.Definition = input.Definition with { Rules = [checking, notifier] };
        using var cancellation = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); if (result.RuleId == notifier.Id) cancellation.Cancel(); return ValueTask.CompletedTask; }, cancellation.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Single(r => r.RuleId == notifier.Id).Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single(r => r.RuleId == checking.Id).Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
        Assert.That(results.Single(r => r.RuleId == checking.Id).ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_CANCELED"));
        Assert.That(summary.Rules.Single(r => r.RuleId == checking.Id).PendingCount, Is.Zero);
    }

    [TestCase(false, TestName = "B27_CancellationCannotOverwriteCompletedPass")]
    [TestCase(true, TestName = "B27_CancellationCannotOverwriteCompletedViolation")]
    public async Task CancelAfterTerminalResultCannotChangeIt(bool bad)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n" +
            (bad ? "1.01 1 100 Rx d 1 00\n1.02 CAN 1 Status: active" : "1.0200001 CAN 1 Status: active\n1.03 CAN 1 Status: active"));
        using var cancellation = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); cancellation.Cancel(); return ValueTask.CompletedTask; }, cancellation.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(bad ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Rules.Single().CanceledCount, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(bad ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Partial));
    }

    [Test]
    public async Task B27_ResultWriteFailureDoesNotCountAnUndeliveredPass()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active");
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => throw new IOException("Synthetic continuous result failure"));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.EqualTo(1));
    }

    [TestCase(0, "CONTINUOUS_DURATION_MUST_BE_POSITIVE")]
    [TestCase(-1, "VALUE_INVALID")]
    [TestCase(1e-29, "DURATION_PRECISION_UNSUPPORTED")]
    [TestCase(1e-26, "DURATION_PRECISION_UNSUPPORTED")]
    public async Task DurationCannotBeInvalidOrSilentlyRounded(double duration, string code)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => r with { ContinuousMilliseconds = TestOperand.Numeric(duration) });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain(code));
    }

    [Test]
    public async Task B27_DurationParameterAndSemanticCodeSurviveSerialization()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active",
            r => r with { ContinuousMilliseconds = TestOperand.Reference("StableTime") });
        input.Definition = input.Definition with { Parameters = [new() { Name = "StableTime", Type = TestParameterType.Duration,
            Unit = "ms", DefaultValue = TestOperand.Numeric(20) }] };
        var bytes = TestCaseSerializer.Serialize(input.Definition);
        var loaded = TestCaseSerializer.Deserialize(bytes);
        Assert.That(loaded.Rules.Single().AssertionMode, Is.EqualTo(TestAssertionMode.ContinuousHold));
        Assert.That(loaded.Rules.Single().ContinuousMilliseconds!.Parameter, Is.EqualTo("StableTime"));
        Assert.That(loaded.Rules.Single().HoldMilliseconds.Number, Is.Zero);
        Assert.That(TestCaseSerializer.Serialize(loaded), Is.EqualTo(bytes));
        input.Definition = loaded;
        var (_, results) = await Run(input);
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
    }

    [Test]
    public async Task B27_UnconfirmedTriggerDoesNotCreateAContinuousCheckAtEarlyEof()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var rows = new List<ProtocolAssertionResult>(); var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (row, _) => { rows.Add(row); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        Assert.That(rows, Is.Empty); Assert.That(audits.Single().ReasonCode, Is.EqualTo("HOLD_INPUT_ENDED"));
        Assert.That(summary.Rules.Single().TriggerCount, Is.Zero);
    }

    [Test]
    public async Task B27_ContinuousDurationDoesNotSilentlyChangeImmediateRules()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01",
            r => r with { AssertionMode = TestAssertionMode.ImmediateState });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("CONTINUOUS_CONFIGURATION_NOT_APPLICABLE"));
    }

    [TestCase(1024, ProtocolRunEndReason.Completed, "CONTINUOUS_HOLD_INPUT_ENDED", TestName = "B27_PendingCapacityExactlyAtLimit")]
    [TestCase(1025, ProtocolRunEndReason.ResourceLimit, "CONTINUOUS_HOLD_RUN_INTERRUPTED", TestName = "B27_PendingCapacityBeyondLimit")]
    public async Task PendingInstancesRemainBoundedAndAreAllClosed(int count, ProtocolRunEndReason end, string reason)
    {
        var frames = new System.Text.StringBuilder("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n");
        for (var i = 0; i < count; i++)
        {
            var time = 1m + i * 0.00002m;
            frames.Append(time.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" 1 100 Rx d 1 01\n");
            frames.Append((time + 0.00001m).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" 1 100 Rx d 1 00\n");
        }
        var input = await CreateInput(frames.ToString(), r => SeparateTarget(r) with { ContinuousMilliseconds = TestOperand.Numeric(1000) });
        var (summary, results) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(end));
        Assert.That(results, Has.Count.EqualTo(1024));
        Assert.That(results.Select(r => r.Verdict), Is.All.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Select(r => r.ReasonCode), Is.All.EqualTo(reason));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1024));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
        if (count > 1024)
        {
            Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("PENDING_INSTANCE_RESOURCE_LIMIT"));
            Assert.That(summary.InputIssues.Single().Source!.FirstLine, Is.EqualTo(2054));
        }
    }

    [TestCase(false, ProtocolAssertionVerdict.Pass, TestName = "B27_EnumValueRemainsMatching")]
    [TestCase(true, ProtocolAssertionVerdict.Violation, TestName = "B27_EnumValueJitterIsNotFiltered")]
    public async Task EnumChecksUseTheDbcRawValue(bool bad, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n" +
            (bad ? "1.01 1 100 Rx d 1 00\n1.02 CAN 1 Status: active" : "1.02 CAN 1 Status: active"),
            r => r with { Trigger = r.Trigger with { Value = TestOperand.Enum(1, "On") }, Target = r.Target with { Value = TestOperand.Enum(1, "On") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (2,10) [10|520] "" ECU
            VAL_ 256 A 0 "Off" 1 "On";
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().InitialTarget!.EnumRawValue, Is.EqualTo(1));
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(bad ? 0 : 1));
        Assert.That(results.Single().Target!.EnumName, Is.EqualTo(bad ? "Off" : "On"));
    }

    [Test]
    public async Task B27_MissingDurationCannotFallBackToTriggerHold()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => r with { ContinuousMilliseconds = null });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("CONTINUOUS_DURATION_REQUIRED"));
    }

    [Test]
    public async Task B27_ResponseConfigurationCannotChangeAContinuousCheck()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => r with
        {
            ResponseMilliseconds = TestOperand.Numeric(50), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Restart
        });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("RESPONSE_CONFIGURATION_NOT_APPLICABLE"));
    }

    [TestCase(false, ProtocolAssertionVerdict.Pass, 3, TestName = "B27_CsvEndpointRemainsMatching")]
    [TestCase(true, ProtocolAssertionVerdict.Violation, 4, TestName = "B27_CsvLaterEndpointRecordIsBad")]
    public async Task CsvUsesTheSameClosedEndpointAndOriginalSourceOrder(bool bad, ProtocolAssertionVerdict verdict, int line)
    {
        var input = await CreateInput("");
        var csv = Path.Combine(directory, "continuous.csv");
        await File.WriteAllTextAsync(csv, "0.99,100,1,00\n1.0,100,1,01\n1.02,100,1,01\n" + (bad ? "1.02,100,1,00\n" : ""));
        var template = new CsvTemplate("Synthetic continuous hold", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(csv, template),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(2));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(line));
        Assert.That(results.Single().Target!.Source.FilePath, Is.EqualTo(csv));
        Assert.That(summary.CsvTemplateSnapshotHash, Has.Length.EqualTo(64));
    }

    private static TestRuleDefinition SeparateTarget(TestRuleDefinition rule) => rule with
    {
        Target = rule.Target with { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", "") }
    };

    private static async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results)> Run(
        (TestCaseDefinition Definition, string DbcPath, string LogPath) input)
    {
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        return (summary, results);
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateInput(string frames,
        Func<TestRuleDefinition, TestRuleDefinition>? change = null, string? dbc = null)
    {
        var dbcPath = Path.Combine(directory, "continuous.dbc");
        await File.WriteAllTextAsync(dbcPath, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var logPath = Path.Combine(directory, "continuous.asc");
        await File.WriteAllTextAsync(logPath, "date Mon Oct 12 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        var condition = new TestSignalCondition
        {
            Signal = new(256, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1)
        };
        var rule = new TestRuleDefinition
        {
            Name = "Independent continuous hold boundary", Trigger = condition, Target = condition,
            AssertionMode = TestAssertionMode.ContinuousHold, ContinuousMilliseconds = TestOperand.Numeric(20)
        };
        return (new() { Name = "Synthetic continuous hold boundary",
            Dbc = new("continuous.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Rules = [change?.Invoke(rule) ?? rule] }, dbcPath, logPath);
    }
}
