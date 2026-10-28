using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

internal static partial class GreenwaySamples
{
    private static IEnumerable<GreenwayScenario> TimeCases() => DebounceCases().Concat(ValidityCases()).Concat(ResponseCases()).Concat(ContinuousCases()).Concat(RetriggerCases());

    private static IEnumerable<GreenwayScenario> DebounceCases()
    {
        var rule = Rule() with { HoldMilliseconds = TestOperand.Numeric(20) };
        var i = 0;
        foreach (var end in new[] { 1.019999m, 1.020000m, 1.020001m })
        {
            var confirmed = end >= 1.02m;
            yield return Scenario("D0" + ++i, "20ms消除抖动_" + end, "Debounce boundary -1 us / exact / +1 us", rule,
                [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Status(end, false, "exit")],
                confirmed ? [Pass(observed: 1.02m) with { Confirmation = 1.02m, Age = 5 }] : [],
                confirmed ? [] : [new(ProtocolTriggerAuditKind.ShortPulse, "HOLD_SHORT_PULSE", 1, end, "enter")]);
        }
        yield return Scenario("D04", "消除抖动结束恰好有效", "Trigger expiry includes its endpoint", rule with { Trigger = Manual(rule.Trigger, 20) },
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Tick(1.02m)], [Pass(observed: 1.02m) with { Confirmation = 1.02m }]);
        yield return Scenario("D05", "消除抖动超出触发有效期", "No continuity across an expired A", rule with { Trigger = Manual(rule.Trigger, 19.999) },
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Tick(1.02m)], [],
            [new(ProtocolTriggerAuditKind.HoldIndeterminate, "HOLD_TRIGGER_EXPIRED", 1, 1.019999m, "enter")]);
        yield return Scenario("D06", "消除抖动未满日志结束", "EOF is not confirmation", rule,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Tick(1.019999m)], [],
            [new(ProtocolTriggerAuditKind.HoldIndeterminate, "HOLD_INPUT_ENDED", 1, 1.019999m, "enter")]);
        yield return Scenario("D07", "消除抖动期间负载不足", "Invalid A cannot count as continuously true", rule,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), new(1.01m, 0x201, [], "invalid"), Tick(1.02m)], [],
            [new(ProtocolTriggerAuditKind.HoldIndeterminate, "HOLD_TRIGGER_INVALID", 1, 1.01m, "enter")]);
        yield return Scenario("D08", "消除抖动确认前已收到响应", "An independent response within debounce is retained from original t0", Response(Rule()) with { HoldMilliseconds = TestOperand.Numeric(20) },
            [Status(.99m, false, "false"), Status(1, true, "enter"), Status(1.01m, true, "response", mos: true), Tick(1.02m)],
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1, "enter", 1.01m, "response", 1, Confirmation: 1.02m, Deadline: 1.05m)]);
    }

    private static IEnumerable<GreenwayScenario> ValidityCases()
    {
        var i = 0;
        foreach (var age in new[] { .049999m, .050000m, .050001m })
        {
            var valid = age <= .05m;
            yield return Scenario("V0" + ++i, "DBC的50ms目标有效期_" + age * 1000, "Automatic DBC expiry boundary", Rule(),
                [Pack(1 - age, 60, "target"), Status(.99m, false, "false"), Status(1, true, "enter")],
                [new(valid ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Indeterminate,
                    valid ? "IMMEDIATE_TARGET_MATCHED" : "DATA_EXPIRED", 1, "enter", 1, "target", 60, Age: age * 1000)]);
        }
        i = 0;
        foreach (var age in new[] { .019999m, .020000m, .020001m })
        {
            var valid = age <= .02m;
            yield return Scenario("V1" + ++i, "手动20ms目标有效期_" + age * 1000, "Manual validity overrides the 50 ms DBC cycle", Rule() with { Target = Manual(Rule().Target, 20) },
                [Pack(1 - age, 60, "target"), Status(.99m, false, "false"), Status(1, true, "enter")],
                [new(valid ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Indeterminate,
                    valid ? "IMMEDIATE_TARGET_MATCHED" : "DATA_EXPIRED", 1, "enter", 1, "target", 60, Age: age * 1000)]);
        }
    }

    private static IEnumerable<GreenwayScenario> ResponseCases()
    {
        var i = 0;
        foreach (var satisfaction in new[] { TestResponseSatisfaction.ReceiveExpectedValue, TestResponseSatisfaction.EnterExpectedValue })
        foreach (var response in new[] { 1.049999m, 1.050000m, 1.050001m })
        {
            var passed = response <= 1.05m;
            yield return Scenario("R" + (++i).ToString("00"), "限时响应_" + satisfaction + "_" + response, "Response deadline -1 us / exact / +1 us", Response(Rule(), satisfaction),
                [Status(.99m, false, "false"), Status(1, true, "enter"), Status(response, true, "response", mos: true)],
                [new(passed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation,
                    passed ? satisfaction == TestResponseSatisfaction.ReceiveExpectedValue ? "RESPONSE_EXPECTED_RECEIVED" : "RESPONSE_EXPECTED_ENTERED" : "RESPONSE_TIMEOUT",
                    1, "enter", passed ? response : 1.05m, passed ? "response" : "enter", passed ? 1 : 0, Deadline: 1.05m)]);
        }
        foreach (var satisfaction in new[] { TestResponseSatisfaction.ReceiveExpectedValue, TestResponseSatisfaction.EnterExpectedValue })
        {
            var received = satisfaction == TestResponseSatisfaction.ReceiveExpectedValue;
            yield return Scenario(received ? "R07" : "R08", "触发前已经满足_" + satisfaction, "Receive accepts a new matching sample; enter requires a false baseline", Response(Rule(), satisfaction),
                [Status(.99m, false, "false", mos: true), Status(1, true, "enter", mos: true), Status(1.02m, true, "response", mos: true), Tick(1.06m)],
                [new(received ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation, received ? "RESPONSE_EXPECTED_RECEIVED" : "RESPONSE_TIMEOUT",
                    1, "enter", received ? 1.02m : 1.05m, "response", 1, Deadline: 1.05m)]);
        }
        var zero = Response(Rule(), ms: 0) with { Trigger = Enum(Permit, 0, PermitText) };
        yield return Scenario("R09", "零期限同时间后到响应", "A later original frame at t0 can be a new response", zero,
            [Allowed(.99m, false, "false"), Status(.995m, false, "target"), Allowed(1, true, "enter"), Status(1, false, "response", mos: true)],
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1, "enter", 1, "response", 1, Deadline: 1)]);
        yield return Scenario("R10", "零期限先到缓存不算响应", "Do not use a pretrigger same-time record as a new response", zero,
            [Allowed(.99m, false, "false"), Status(1, false, "target", mos: true), Allowed(1, true, "enter"), Tick(1.001m)],
            [new(ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", 1, "enter", 1, "target", 1, Deadline: 1)]);
        yield return Scenario("R11", "响应期限之前日志结束", "Insufficient observation is not a protocol timeout", Response(Rule()),
            [Status(.99m, false, "false"), Status(1, true, "enter"), Tick(1.049999m)],
            [new(ProtocolAssertionVerdict.Indeterminate, "RESPONSE_INPUT_ENDED", 1, "enter", 1.049999m, "enter", 0, Deadline: 1.05m)]);
    }

    private static IEnumerable<GreenwayScenario> ContinuousCases()
    {
        var hold = Rule() with { AssertionMode = TestAssertionMode.ContinuousHold, ContinuousMilliseconds = TestOperand.Numeric(20) };
        var i = 0;
        foreach (var bad in new[] { 1.019999m, 1.020000m, 1.020001m })
        {
            var passed = bad > 1.02m;
            yield return Scenario("H0" + ++i, "连续保持坏值_" + bad, "The inclusive endpoint must also match", hold,
                [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Pack(bad, 59.9m, "bad")],
                [new(passed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation,
                    passed ? "CONTINUOUS_HOLD_COMPLETED" : "CONTINUOUS_HOLD_MISMATCHED", 1, "enter", passed ? 1.02m : bad, passed ? "target" : "bad", passed ? 60 : 59.9m, Deadline: 1.02m)]);
        }
        yield return Scenario("H04", "连续保持20ms成功", "Enough matching real data throughout", hold,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Pack(1.01m, 60, "refresh"), Tick(1.02m)],
            [new(ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", 1, "enter", 1.02m, "refresh", 60, Deadline: 1.02m)]);
        yield return Scenario("H05", "连续保持提前EOF", "A few good samples do not prove an uncovered interval", hold,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Tick(1.019999m)],
            [new(ProtocolAssertionVerdict.Indeterminate, "CONTINUOUS_HOLD_INPUT_ENDED", 1, "enter", 1.019999m, "target", 60, Deadline: 1.02m)]);
        yield return Scenario("H06", "连续保持期间数据失效", "Manual validity gap cannot be bridged", hold with { Target = Manual(hold.Target, 10) },
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Tick(1.02m)],
            [new(ProtocolAssertionVerdict.Indeterminate, "CONTINUOUS_HOLD_DATA_EXPIRED", 1, "enter", 1.005m, "target", 60, Deadline: 1.02m)]);
        yield return Scenario("H07", "违例结束本次但允许新触发", "No restart of the failed hold; later entry is independent", hold,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Pack(1.01m, 59.9m, "bad"),
                Status(1.02m, false, "exit"), Pack(1.025m, 60, "good"), Status(1.03m, true, "again"), Tick(1.05m)],
            [new(ProtocolAssertionVerdict.Violation, "CONTINUOUS_HOLD_MISMATCHED", 1, "enter", 1.01m, "bad", 59.9m, Deadline: 1.02m),
             new(ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", 1.03m, "again", 1.05m, "good", 60, Deadline: 1.05m)]);
        var constraint = Rule() with { AssertionMode = TestAssertionMode.ContinuousConstraint, Target = Enum(DischargeMos, 1, "ON") };
        yield return Scenario("C01", "同帧退出与目标变坏", "A exit has priority in the same original frame", constraint,
            [Status(.99m, false, "false"), Status(1, true, "enter", discharge: true), Status(1.02m, false, "exit")],
            [new(ProtocolAssertionVerdict.Pass, "CONSTRAINT_CONDITION_EXITED", 1, "enter", 1.02m, "enter", 1)]);
        yield return Scenario("C02", "早一帧违例不被退出覆盖", "An earlier bad B is terminal", constraint,
            [Status(.99m, false, "false"), Status(1, true, "enter", discharge: true), Status(1.01m, true, "bad"), Status(1.02m, false, "exit")],
            [new(ProtocolAssertionVerdict.Violation, "CONSTRAINT_TARGET_MISMATCHED", 1, "enter", 1.01m, "bad", 0)]);
        yield return Scenario("C03", "持续约束正常有限EOF", "Normal end proves only the observed interval", constraint,
            [Status(.99m, false, "false"), Status(1, true, "enter", discharge: true), Status(1.02m, true, "last", discharge: true)],
            [new(ProtocolAssertionVerdict.Pass, "CONSTRAINT_OBSERVATION_COMPLETED", 1, "enter", 1.02m, "last", 1)]);
        yield return Scenario("C04", "持续约束A超龄", "Expired trigger is not a definite exit", constraint with { Trigger = Manual(constraint.Trigger, 5) },
            [Status(.999m, false, "false"), Status(1, true, "enter", discharge: true), Tick(1.006m)],
            [new(ProtocolAssertionVerdict.Indeterminate, "CONSTRAINT_TRIGGER_EXPIRED", 1, "enter", 1.005m, "enter", 1)]);
    }

    private static IEnumerable<GreenwayScenario> RetriggerCases()
    {
        var i = 0;
        foreach (var policy in new[] { TestRetriggerPolicy.Independent, TestRetriggerPolicy.IgnoreOverlap, TestRetriggerPolicy.Restart })
        {
            GreenwayExpected[] expected = policy switch
            {
                TestRetriggerPolicy.Independent => [new(ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", 1, "enter", 1.05m, "again", 0, Deadline: 1.05m),
                    new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.02m, "again", 1.06m, "response", 1, Deadline: 1.07m)],
                TestRetriggerPolicy.IgnoreOverlap => [new(ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", 1, "enter", 1.05m, "again", 0, Deadline: 1.05m)],
                _ => [new(ProtocolAssertionVerdict.Replaced, "RESPONSE_REPLACED", 1, "enter", 1.02m, "again", 0, Deadline: 1.05m),
                    new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.02m, "again", 1.06m, "response", 1, Deadline: 1.07m)]
            };
            yield return Scenario("G0" + ++i, "响应等待再次触发_" + policy, "Independent / ignore / restart preserve separate outcomes", Response(Rule(), retrigger: policy),
                [Status(.99m, false, "false"), Status(1, true, "enter"), Status(1.01m, false, "exit"), Status(1.02m, true, "again"), Status(1.06m, true, "response", mos: true)],
                expected, policy == TestRetriggerPolicy.IgnoreOverlap ? [new(ProtocolTriggerAuditKind.OverlapIgnored, "RESPONSE_OVERLAP_IGNORED", 1.02m, 1.02m, "again")] : []);
        }
    }
}
