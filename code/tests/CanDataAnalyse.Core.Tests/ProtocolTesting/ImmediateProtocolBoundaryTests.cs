using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ImmediateProtocolBoundaryTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp() { directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task FreshTargetBeforeFalseToTrueTriggerPassesWithOriginalEvidence()
    {
        var input = await CreateInput("""
            0.9000000 1 100 Rx d 1 00
            0.9500000 1 101 Rx d 1 01
            1.0000000 1 100 Rx d 1 01
            """);
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath,
            new(input.LogPath), (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        Assert.Multiple(() =>
        {
            Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
            Assert.That(results[0].Target!.AgeMilliseconds, Is.EqualTo(50m));
            Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(5));
            Assert.That(results[0].TriggerSource.FirstLine, Is.EqualTo(6));
        });
    }

    [TestCase("0.9000001", "99.9999", ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", TestName = "B01_Before100ms")]
    [TestCase("0.9000000", "100", ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", TestName = "B01_Exactly100ms")]
    [TestCase("0.8999999", "100.0001", ProtocolAssertionVerdict.Indeterminate, "DATA_EXPIRED", TestName = "B01_After100ms")]
    public async Task TargetAgeBoundaryHasAnIndependentSyntheticMessage(string timestamp, string age,
        ProtocolAssertionVerdict verdict, string reason)
    {
        var input = await CreateInput($"{timestamp} 1 101 Rx d 1 01\n0.9500000 1 100 Rx d 1 00\n1.0000000 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.Multiple(() =>
        {
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].Verdict, Is.EqualTo(verdict));
            Assert.That(results[0].ReasonCode, Is.EqualTo(reason));
            Assert.That(results[0].Target!.AgeMilliseconds, Is.EqualTo(decimal.Parse(age, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
            Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(4));
            Assert.That(summary.Verdict, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Indeterminate));
        });
    }

    [TestCase(TestComparison.Greater, "09", ProtocolAssertionVerdict.Violation, TestName = "B05_Greater_Below")]
    [TestCase(TestComparison.Greater, "0A", ProtocolAssertionVerdict.Violation, TestName = "B05_Greater_Equal")]
    [TestCase(TestComparison.Greater, "0B", ProtocolAssertionVerdict.Pass, TestName = "B05_Greater_Above")]
    [TestCase(TestComparison.GreaterOrEqual, "09", ProtocolAssertionVerdict.Violation, TestName = "B05_GreaterOrEqual_Below")]
    [TestCase(TestComparison.GreaterOrEqual, "0A", ProtocolAssertionVerdict.Pass, TestName = "B05_GreaterOrEqual_Equal")]
    [TestCase(TestComparison.GreaterOrEqual, "0B", ProtocolAssertionVerdict.Pass, TestName = "B05_GreaterOrEqual_Above")]
    [TestCase(TestComparison.Less, "09", ProtocolAssertionVerdict.Pass, TestName = "B05_Less_Below")]
    [TestCase(TestComparison.Less, "0A", ProtocolAssertionVerdict.Violation, TestName = "B05_Less_Equal")]
    [TestCase(TestComparison.Less, "0B", ProtocolAssertionVerdict.Violation, TestName = "B05_Less_Above")]
    [TestCase(TestComparison.LessOrEqual, "09", ProtocolAssertionVerdict.Pass, TestName = "B05_LessOrEqual_Below")]
    [TestCase(TestComparison.LessOrEqual, "0A", ProtocolAssertionVerdict.Pass, TestName = "B05_LessOrEqual_Equal")]
    [TestCase(TestComparison.LessOrEqual, "0B", ProtocolAssertionVerdict.Violation, TestName = "B05_LessOrEqual_Above")]
    public async Task ComparisonBoundaryUsesAnIndependentTargetPayload(TestComparison comparison, string payload, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"0.9000000 1 100 Rx d 1 00\n0.9500000 1 101 Rx d 1 {payload}\n1.0000000 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Comparison = comparison, Value = TestOperand.Numeric(10) } });
        var (summary, results) = await Run(input);
        Assert.Multiple(() =>
        {
            Assert.That(results.Single().Verdict, Is.EqualTo(expected));
            Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
            Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
            Assert.That(summary.Verdict, Is.EqualTo(expected == ProtocolAssertionVerdict.Pass ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
        });
    }

    [TestCase(TestComparison.Equal, "07", ProtocolAssertionVerdict.Violation, TestName = "B04_Equal_OutsideLower")]
    [TestCase(TestComparison.Equal, "08", ProtocolAssertionVerdict.Pass, TestName = "B04_Equal_AtLowerTolerance")]
    [TestCase(TestComparison.Equal, "0A", ProtocolAssertionVerdict.Pass, TestName = "B04_Equal_InsideTolerance")]
    [TestCase(TestComparison.Equal, "0C", ProtocolAssertionVerdict.Pass, TestName = "B04_Equal_AtUpperTolerance")]
    [TestCase(TestComparison.Equal, "0D", ProtocolAssertionVerdict.Violation, TestName = "B04_Equal_OutsideUpper")]
    [TestCase(TestComparison.NotEqual, "07", ProtocolAssertionVerdict.Pass, TestName = "B04_NotEqual_OutsideLower")]
    [TestCase(TestComparison.NotEqual, "08", ProtocolAssertionVerdict.Violation, TestName = "B04_NotEqual_AtLowerTolerance")]
    [TestCase(TestComparison.NotEqual, "0A", ProtocolAssertionVerdict.Violation, TestName = "B04_NotEqual_InsideTolerance")]
    [TestCase(TestComparison.NotEqual, "0C", ProtocolAssertionVerdict.Violation, TestName = "B04_NotEqual_AtUpperTolerance")]
    [TestCase(TestComparison.NotEqual, "0D", ProtocolAssertionVerdict.Pass, TestName = "B04_NotEqual_OutsideUpper")]
    public async Task ToleranceBoundaryUsesIndependentValuesOnBothSides(TestComparison comparison, string payload, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"0.9000000 1 100 Rx d 1 00\n0.9500000 1 101 Rx d 1 {payload}\n1.0000000 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Comparison = comparison, Value = TestOperand.Numeric(10), Tolerance = TestOperand.Numeric(2) } });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(expected == ProtocolAssertionVerdict.Pass
            ? "IMMEDIATE_TARGET_MATCHED" : "IMMEDIATE_TARGET_MISMATCHED"));
    }

    [TestCase("", "TARGET_NO_SAMPLE", TestName = "B02_TargetNeverReceived")]
    [TestCase("0.9500000 1 101 Rx d 0\n", "DECODE_INVALID", TestName = "B02_TargetPayloadTooShort")]
    public async Task MissingOrInvalidTargetIsNotAZeroOrViolation(string target, string reason)
    {
        var input = await CreateInput("0.9000000 1 100 Rx d 1 00\n" + target + "1.0000000 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
    }

    [TestCase(true, ProtocolAssertionVerdict.Pass, TestName = "B03_TargetAtSameTimeBeforeTrigger")]
    [TestCase(false, ProtocolAssertionVerdict.Indeterminate, TestName = "B03_TargetAtSameTimeAfterTrigger")]
    public async Task EqualTimestampStillUsesOriginalSourceOrder(bool targetFirst, ProtocolAssertionVerdict expected)
    {
        var target = "1.0000000 2 101 Tx d 1 01";
        var trigger = "1.0000000 1 100 Rx d 1 01";
        var input = await CreateInput("0.9500000 1 100 Rx d 1 00\n" + (targetFirst ? target + "\n" + trigger : trigger + "\n" + target));
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(targetFirst ? 6 : 5));
        if (targetFirst) Assert.That(results.Single().Target!.AgeMilliseconds, Is.Zero);
        else Assert.That(results.Single().Target, Is.Null);
    }

    [TestCase(false, 0, TestName = "B07_AlreadyTrueRequiresExitByDefault")]
    [TestCase(true, 1, TestName = "B07_AlreadyTrueExplicitImmediateTrigger")]
    public async Task InitialTruthHandlingIsExplicit(bool immediate, int count)
    {
        var input = await CreateInput("0.9500000 1 101 Rx d 1 01\n1.0000000 1 100 Rx d 1 01",
            r => r with { InitialCondition = immediate ? TestInitialConditionHandling.TriggerIfAlreadyTrue : TestInitialConditionHandling.RequireExitThenEntry });
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(count));
        Assert.That(summary.Rules.Single().State, Is.EqualTo(immediate ? ProtocolRuleState.Completed : ProtocolRuleState.NotTriggered));
        Assert.That(summary.Verdict, Is.EqualTo(immediate ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.NoEffectiveVerdict));
    }

    [Test]
    public async Task B08_ContinuousTrueDoesNotProduceRepeatedTriggers()
    {
        var input = await CreateInput("0.9500000 1 100 Rx d 1 00\n0.9700000 1 101 Rx d 1 01\n1.0000000 1 100 Rx d 1 01\n1.0500000 1 100 Rx d 1 01\n1.1000000 1 100 Rx d 1 01");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
    }

    [Test]
    public async Task B08_InvalidConditionIsUnknownNotFalseAndCannotRearm()
    {
        var input = await CreateInput("0.9500000 1 100 Rx d 1 00\n0.9700000 1 101 Rx d 1 01\n1.0000000 1 100 Rx d 1 01\n1.0500000 1 100 Rx d 0\n1.0600000 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Rules.Single().State, Is.EqualTo(ProtocolRuleState.Indeterminate));
    }

    [Test]
    public async Task B08_ExpiredConditionThenTrueCannotPretendThereWasAnExit()
    {
        var input = await CreateInput("0.9500000 1 100 Rx d 1 00\n0.9700000 1 101 Rx d 1 01\n1.0000000 1 100 Rx d 1 01\n1.1000001 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
    }

    [Test]
    public async Task B03_SameFrameTargetIsDecodedBeforeEvaluatingTrigger()
    {
        var input = await CreateInput("0.9500000 1 100 Rx d 2 00 00\n1.0000000 1 100 Rx d 2 01 01",
            r => r with { Target = r.Target with { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ B : 8|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.Source, Is.EqualTo(results.Single().TriggerSource));
    }

    [Test]
    public async Task B06_EnumUsesRawValueNotScaledPhysicalValue()
    {
        var input = await CreateInput("0.9000000 1 100 Rx d 1 00\n0.9500000 1 101 Rx d 1 00\n1.0000000 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Value = TestOperand.Enum(0, "Off") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (0.5,10) [10|100] "" ECU
            VAL_ 257 B 0 "Off" 1 "On";
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.EnumRawValue, Is.Zero);
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(10m));
    }

    [TestCase("0.9600000 1 102 Rx d 1 01\n0.9700000 1 103 Rx d 1 01\n", ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", TestName = "B11_AllPreconditionsTrue")]
    [TestCase("0.9600000 1 102 Rx d 1 00\n", ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", TestName = "B11_FalsePreconditionDominatesMissingOther")]
    [TestCase("0.9600000 1 102 Rx d 1 01\n", ProtocolAssertionVerdict.Indeterminate, "PRECONDITION_UNKNOWN", TestName = "B11_TruePlusMissingPrecondition")]
    public async Task PreconditionsUseIndependentGateMessages(string gates, ProtocolAssertionVerdict expected, string reason)
    {
        var input = await CreateInput("0.9000000 1 100 Rx d 1 00\n0.9500000 1 101 Rx d 1 01\n" + gates + "1.0000000 1 100 Rx d 1 01",
            r => r with { Preconditions = [new()
            {
                Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1)
            }, new()
            {
                Signal = new(259, CanFrameFormat.Standard, null, "OtherGate", "Q", ""), Value = TestOperand.Numeric(1)
            }] });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(results.Single().Preconditions, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task B24_TargetProtocolMismatchCannotProduceFalseViolation()
    {
        var input = await CreateInput("0.9000000 1 100 Rx d 1 00\n0.9500000 1 101 Rx d 1 01\n1.0000000 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Signal = r.Target.Signal! with { RequiredProtocol = CanProtocolType.CanFd } } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "VFrameFormat" ENUM "StandardCAN","StandardCAN_FD";
            BA_ "VFrameFormat" BO_ 257 1;
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("PROTOCOL_MISMATCH"));
    }

    [Test]
    public async Task B24_StandardAndExtendedSameIdRemainDistinctAcrossChannels()
    {
        var input = await CreateInput("0.9000000 1 100 Rx d 1 00\n0.9500000 2 100x Tx d 1 01\n1.0000000 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Signal = new(256, CanFrameFormat.Extended, null, "Target", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 2147483904 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.Signal.Format, Is.EqualTo(CanFrameFormat.Extended));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [TestCase(TestAssertionMode.ContinuousConstraint, 20)]
    public async Task ResponseConfigurationCannotSilentlyTurnIntoAConstraint(TestAssertionMode mode, double hold)
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01", r => r with
        {
            AssertionMode = mode, HoldMilliseconds = TestOperand.Numeric(hold), ResponseMilliseconds = TestOperand.Numeric(100),
            ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent
        });
        var published = 0;
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
                (_, _) => { published++; return ValueTask.CompletedTask; }));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("RESPONSE_CONFIGURATION_NOT_APPLICABLE"));
        Assert.That(published, Is.Zero);
    }

    [TestCase("0.9 1 100 Rx d 1 00\n0.8 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01", "SOURCE_TIME_REGRESSION", TestName = "B21_BackwardTimeRejectsBeforeVerdict")]
    [TestCase("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 2 01\n1.0 1 100 Rx d 1 01", "SOURCE_RECORD_INVALID", TestName = "B21_BrokenPayloadRejectsBeforeVerdict")]
    [TestCase("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\nbase hex timestamps relative\n0.1 1 100 Rx d 1 01", "TIME_CONTEXT_CHANGED", TestName = "B21_TimeContextChangeRejectsBeforeVerdict")]
    [TestCase("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\ninvalid 1 ErrorFrame", "SOURCE_TIME_MISSING", TestName = "B21_ErrorFrameWithoutTimeRejectsBeforeVerdict")]
    [TestCase("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n0.97 UnknownEvent\n1.0 1 100 Rx d 1 01", "UNRECOGNIZED_TIMED_EVENT", TestName = "B21_UnknownTimedEventRejectsBeforeVerdict")]
    public async Task InvalidInputCannotBeBlamedOnDevice(string frames, string issue)
    {
        var input = await CreateInput(frames);
        var (summary, results) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.InputIssues.Select(i => i.Code), Does.Contain(issue));
        Assert.That(results, Is.Empty);
    }

    [Test]
    public async Task B23_CsvUnixExactAgeAndMultilineEvidenceRunThroughRealParser()
    {
        var input = await CreateInput("");
        var csv = Path.Combine(directory, "boundary.csv");
        await File.WriteAllTextAsync(csv, "1700000000.0000001,101,1,01,\"first\nsecond\"\n1700000000.0500001,100,1,00,ok\n1700000000.1000001,100,1,01,ok\n");
        var template = new CsvTemplate("Synthetic", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), CsvTimestampFormat.UnixTimestamp,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(csv, template),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.EqualTo(100m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(1));
        Assert.That(results.Single().Target!.Source.LastLine, Is.EqualTo(2));
        Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(4));
        Assert.That(summary.CsvTemplateSnapshotHash, Has.Length.EqualTo(64));
    }

    [Test]
    public async Task B20_CancelDuringPublicationPreservesTerminalVerdictAndMarksRunCanceled()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.05 1 100 Rx d 1 00\n1.06 1 100 Rx d 1 01");
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); cancel.Cancel(); return ValueTask.CompletedTask; }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Partial));
    }

    [Test]
    public async Task B20_CanceledBeforeStartNeverPublishesOrReportsPass()
    {
        var input = await CreateInput("1.0 1 100 Rx d 1 01");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var published = 0;
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => { published++; return ValueTask.CompletedTask; }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.NoEffectiveVerdict));
        Assert.That(published, Is.Zero);
    }

    [Test]
    public async Task B26_ResultWriterFailureIsNotADeviceViolation()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01");
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => throw new IOException("Synthetic write failure."));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RESULT_CONSUMER_FAILED"));
        Assert.That(summary.Rules.Single().Violations, Is.Zero);
    }

    [Test]
    public async Task B25_SlowConsumerDoesNotChangeBusinessVerdictOrTime()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01");
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            async (result, token) => { await Task.Delay(20, token); results.Add(result); });
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.EqualTo(50m));
    }

    [Test]
    public async Task B04_ZeroToleranceDoesNotNeedFloatingPointEpsilonForDbcScale()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 03\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Value = TestOperand.Numeric(0.3), Tolerance = TestOperand.Numeric(0) } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (0.1,0) [0|25.5] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(0.3m));
    }

    [Test]
    public async Task B06_ValidRawEnumDoesNotDependOnDecimalPhysicalRange()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Value = TestOperand.Enum(1, "On") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1e40,0) [0|1e50] "" ECU
            VAL_ 257 B 0 "Off" 1 "On";
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(1));
        Assert.That(results.Single().Target!.EnumName, Is.EqualTo("On"));
    }

    [Test]
    public async Task B25_FileModificationCalendarDoesNotChangeRelativeBusinessTime()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01");
        var first = await Run(input);
        File.SetLastWriteTimeUtc(input.LogPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var second = await Run(input);
        Assert.That(second.Summary.RunId, Is.Not.EqualTo(first.Summary.RunId));
        Assert.That(second.Summary.LogContentHash, Is.EqualTo(first.Summary.LogContentHash));
        Assert.That(second.Results.Single().TriggerSeconds, Is.EqualTo(first.Results.Single().TriggerSeconds));
        Assert.That(second.Results.Single().Verdict, Is.EqualTo(first.Results.Single().Verdict));
        Assert.That(second.Results.Single().RunId, Is.EqualTo(second.Summary.RunId));
    }

    [Test]
    public async Task RecordingMetadataCannotBeBypassedAsAnOrdinaryAsc()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01");
        await File.WriteAllTextAsync(input.LogPath + ".meta.jsonl", "{}\n");
        var (summary, results) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RECORDING_SET_ADAPTER_REQUIRED"));
        Assert.That(results, Is.Empty);
    }

    [TestCase("0.8500001", "149.9999", ProtocolAssertionVerdict.Pass, TestName = "B01_Manual150ms_Before")]
    [TestCase("0.8500000", "150", ProtocolAssertionVerdict.Pass, TestName = "B01_Manual150ms_Equal")]
    [TestCase("0.8499999", "150.0001", ProtocolAssertionVerdict.Indeterminate, TestName = "B01_Manual150ms_After")]
    public async Task ManualValidityIsActuallyUsedForEachBoundary(string time, string age, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"{time} 1 101 Rx d 1 01\n0.95 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 150 } } });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.EqualTo(decimal.Parse(age, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(results.Single().Target!.DataValidity.Milliseconds, Is.EqualTo(150));
        Assert.That(results.Single().Target!.DataValidity.Source, Is.EqualTo(TestDataValiditySource.ManualOverride));
    }

    [TestCase("0.8000001", ProtocolAssertionVerdict.Pass, TestName = "B01_Dbc200ms_Before")]
    [TestCase("0.8000000", ProtocolAssertionVerdict.Pass, TestName = "B01_Dbc200ms_Equal")]
    [TestCase("0.7999999", ProtocolAssertionVerdict.Indeterminate, TestName = "B01_Dbc200ms_After")]
    public async Task DifferentMessageCyclesAreNotMergedIntoOneValidity(string time, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"{time} 1 101 Rx d 1 01\n0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", dbc: """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "GenMsgCycleTime" INT 0 1000;
            BA_ "GenMsgCycleTime" BO_ 256 20;
            BA_ "GenMsgCycleTime" BO_ 257 200;
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().Target!.DataValidity.Milliseconds, Is.EqualTo(200));
        Assert.That(results.Single().Target!.DataValidity.Source, Is.EqualTo(TestDataValiditySource.DbcMessageCycle));
    }

    [Test]
    public async Task NumericParameterIsResolvedInRealMessageCheck()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Value = TestOperand.Reference("Expected") } });
        input.Definition = input.Definition with { Parameters = [new()
        {
            Name = "Expected", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(1)
        }] };
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [TestCase(TestComparison.Greater, "09", "09", false, TestName = "B05_TriggerGreater_Below")]
    [TestCase(TestComparison.Greater, "09", "0A", false, TestName = "B05_TriggerGreater_Equal")]
    [TestCase(TestComparison.Greater, "09", "0B", true, TestName = "B05_TriggerGreater_Above")]
    [TestCase(TestComparison.GreaterOrEqual, "09", "09", false, TestName = "B05_TriggerGreaterOrEqual_Below")]
    [TestCase(TestComparison.GreaterOrEqual, "09", "0A", true, TestName = "B05_TriggerGreaterOrEqual_Equal")]
    [TestCase(TestComparison.GreaterOrEqual, "09", "0B", true, TestName = "B05_TriggerGreaterOrEqual_Above")]
    [TestCase(TestComparison.Less, "0B", "09", true, TestName = "B05_TriggerLess_Below")]
    [TestCase(TestComparison.Less, "0B", "0A", false, TestName = "B05_TriggerLess_Equal")]
    [TestCase(TestComparison.Less, "0B", "0B", false, TestName = "B05_TriggerLess_Above")]
    [TestCase(TestComparison.LessOrEqual, "0B", "09", true, TestName = "B05_TriggerLessOrEqual_Below")]
    [TestCase(TestComparison.LessOrEqual, "0B", "0A", true, TestName = "B05_TriggerLessOrEqual_Equal")]
    [TestCase(TestComparison.LessOrEqual, "0B", "0B", false, TestName = "B05_TriggerLessOrEqual_Above")]
    public async Task TriggerThresholdHasIndependentEntryBoundary(TestComparison comparison, string initial, string final, bool enters)
    {
        var input = await CreateInput($"0.9 1 100 Rx d 1 {initial}\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 {final}",
            r => r with { Trigger = r.Trigger with { Comparison = comparison, Value = TestOperand.Numeric(10) } });
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(enters ? 1 : 0));
        Assert.That(summary.Verdict, Is.EqualTo(enters ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.NoEffectiveVerdict));
        if (enters)
        {
            Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
            Assert.That(results[0].TriggerSource.FirstLine, Is.EqualTo(6));
        }
        else Assert.That(summary.Rules.Single().State, Is.EqualTo(ProtocolRuleState.NotTriggered));
    }

    [TestCase("0.9000001", "99.9999", true, TestName = "B01_Precondition_Before100ms")]
    [TestCase("0.9000000", "100", true, TestName = "B01_Precondition_Exactly100ms")]
    [TestCase("0.8999999", "100.0001", false, TestName = "B01_Precondition_After100ms")]
    public async Task PreconditionAgeBoundaryDoesNotBecomeAFalseGate(string time, string age, bool fresh)
    {
        var input = await CreateInput($"{time} 1 102 Rx d 1 01\n0.95 1 100 Rx d 1 00\n0.97 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01",
            r => r with { Preconditions = [new()
            {
                Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1)
            }] });
        var (_, results) = await Run(input);
        var result = results.Single();
        Assert.That(result.Verdict, Is.EqualTo(fresh ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Indeterminate));
        Assert.That(result.ReasonCode, Is.EqualTo(fresh ? "IMMEDIATE_TARGET_MATCHED" : "PRECONDITION_UNKNOWN"));
        Assert.That(result.Preconditions.Single()!.AgeMilliseconds,
            Is.EqualTo(decimal.Parse(age, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(result.Preconditions.Single()!.Source.FirstLine, Is.EqualTo(4));
    }

    [TestCase("0.9000001", true, TestName = "B01_TriggerHistory_Before100ms")]
    [TestCase("0.9000000", true, TestName = "B01_TriggerHistory_Exactly100ms")]
    [TestCase("0.8999999", false, TestName = "B01_TriggerHistory_After100ms")]
    public async Task ExpiredFalseTriggerCannotProveAnEntryAcrossUnknownTime(string time, bool enters)
    {
        var input = await CreateInput($"{time} 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(enters ? 1 : 0));
        Assert.That(summary.Verdict, Is.EqualTo(enters ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().State, Is.EqualTo(enters ? ProtocolRuleState.Completed : ProtocolRuleState.Indeterminate));
    }

    [TestCase(TestComparison.Equal, "00", ProtocolAssertionVerdict.Violation, TestName = "B04_ZeroToleranceEqual_Below")]
    [TestCase(TestComparison.Equal, "01", ProtocolAssertionVerdict.Pass, TestName = "B04_ZeroToleranceEqual_Exact")]
    [TestCase(TestComparison.Equal, "02", ProtocolAssertionVerdict.Violation, TestName = "B04_ZeroToleranceEqual_Above")]
    [TestCase(TestComparison.NotEqual, "00", ProtocolAssertionVerdict.Pass, TestName = "B04_ZeroToleranceNotEqual_Below")]
    [TestCase(TestComparison.NotEqual, "01", ProtocolAssertionVerdict.Violation, TestName = "B04_ZeroToleranceNotEqual_Exact")]
    [TestCase(TestComparison.NotEqual, "02", ProtocolAssertionVerdict.Pass, TestName = "B04_ZeroToleranceNotEqual_Above")]
    public async Task ZeroToleranceDoesNotWidenEquality(TestComparison comparison, string payload, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 {payload}\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Comparison = comparison, Tolerance = TestOperand.Numeric(0) } });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().Target!.NumericValue,
            Is.EqualTo(Convert.ToInt32(payload, 16)));
    }

    [Test]
    public async Task B08_ExplicitFalseRearmsExactlyOneLaterEntry()
    {
        var input = await CreateInput("0.95 1 100 Rx d 1 00\n0.99 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.04 1 100 Rx d 1 00\n1.08 1 100 Rx d 1 01");
        var (_, results) = await Run(input);
        Assert.That(results.Select(r => r.TriggerSeconds), Is.EqualTo(new[] { 1m, 1.08m }));
        Assert.That(results.Select(r => r.InstanceNumber), Is.EqualTo(new[] { 1L, 2L }));
        Assert.That(results.All(r => r.Verdict == ProtocolAssertionVerdict.Pass), Is.True);
    }

    [TestCase("", TestName = "B02_EmptyLogIsNotAPass")]
    [TestCase("1.0 2 101 Tx d 1 01", TestName = "B02_OnlyTargetLogIsNotAPass")]
    public async Task NoTriggerSamplesHaveAnExplicitUnknownSummary(string frames)
    {
        var input = await CreateInput(frames);
        var (summary, results) = await Run(input);
        Assert.That(results, Is.Empty);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().State, Is.EqualTo(ProtocolRuleState.Indeterminate));
    }

    [TestCase("1.05 1 101 Rx r 1", TestName = "B22_RtrCannotRefreshTarget")]
    [TestCase("1.05 1 ErrorFrame", TestName = "B22_ErrorFrameCannotRefreshTarget")]
    [TestCase("1.05 CAN 1 Status: active", TestName = "B22_InternalEventCannotRefreshTarget")]
    [TestCase("1.05 2 102 Tx d 1 01", TestName = "B22_UnrelatedFrameCannotRefreshTarget")]
    public async Task NonTargetEventsNeverInventTargetSamples(string middle)
    {
        var input = await CreateInput("1.0 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 00\n" + middle + "\n1.1000001 1 100 Rx d 1 01");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("DATA_EXPIRED"));
        Assert.That(results.Single().Target!.SampleSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(4));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.EqualTo(100.0001m));
    }

    [Test]
    public async Task B24_SameSignalNameInDifferentMessagesDoesNotMixValues()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 2 101 Tx d 1 07\n1.0 1 100 Rx d 1 01",
            r => r with
            {
                Trigger = r.Trigger with { Signal = r.Trigger.Signal! with { SignalName = "State" } },
                Target = r.Target with { Signal = r.Target.Signal! with { SignalName = "State" }, Value = TestOperand.Numeric(7) }
            }, """
            BO_ 256 Condition: 8 ECU
             SG_ State : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ State : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(7m));
        Assert.That(results.Single().Target!.Signal.MessageId, Is.EqualTo(257));
    }

    [TestCase("64|8@1+", TestName = "B24_CanFdIntelAfterEighthByte")]
    [TestCase("71|8@0+", TestName = "B24_CanFdMotorolaAfterEighthByte")]
    public async Task CanFdPayloadBeyondClassicBoundaryUsesRealDecoder(string bitField)
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 CANFD 2 Rx 101 0 0 9 12 00 00 00 00 00 00 00 00 01 00 00 00\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Signal = r.Target.Signal! with { RequiredProtocol = CanProtocolType.CanFd } } },
            $"BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 12 ECU\n SG_ B : {bitField} (1,0) [0|255] \"\" ECU\n");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(1m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [Test]
    public async Task B04_UnrepresentableScaledOffsetCannotPassByDecimalRounding()
    {
        var input = await CreateInput("0.9 1 100 Rx d 1 00\n0.95 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01",
            r => r with { Target = r.Target with { Value = TestOperand.Numeric(1e20), Tolerance = TestOperand.Numeric(0) } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1e20,1e-10) [0|1e23] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("NUMERIC_PRECISION_UNSUPPORTED"));
        Assert.That(results.Single().Target!.NumericValue, Is.Null);
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(1));
    }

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
        var dbcPath = Path.Combine(directory, "boundary.dbc");
        await File.WriteAllTextAsync(dbcPath, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 259 OtherGate: 8 ECU
             SG_ Q : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var logPath = Path.Combine(directory, "boundary.asc");
        await File.WriteAllTextAsync(logPath, "date Mon Oct 12 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        var rule = new TestRuleDefinition
        {
            Name = "Independent boundary", Trigger = new()
            {
                Signal = new(256, CanFrameFormat.Standard, null, "Condition", "A", ""),
                Comparison = TestComparison.Equal, Value = TestOperand.Numeric(1)
            }, Target = new()
            {
                Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", ""),
                Comparison = TestComparison.Equal, Value = TestOperand.Numeric(1)
            }
        };
        return (new() { Name = "Synthetic boundary", Dbc = new("boundary.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Rules = [change?.Invoke(rule) ?? rule] }, dbcPath, logPath);
    }
}
