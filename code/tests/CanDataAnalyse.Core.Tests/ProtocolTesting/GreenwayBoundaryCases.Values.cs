using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

internal static partial class GreenwaySamples
{
    private static IEnumerable<GreenwayScenario> ValueCases() => Comparisons().Concat(Preconditions()).Concat(SourceCases()).Concat(ParameterCases());
    private static IEnumerable<GreenwayScenario> Comparisons()
    {
        var i = 0;
        var table = new[]
        {
            (TestComparison.Equal, new[] { false, true, false }), (TestComparison.NotEqual, new[] { true, false, true }),
            (TestComparison.Greater, new[] { false, false, true }), (TestComparison.GreaterOrEqual, new[] { false, true, true }),
            (TestComparison.Less, new[] { true, false, false }), (TestComparison.LessOrEqual, new[] { true, true, false })
        };
        foreach (var (comparison, expected) in table)
        for (var j = 0; j < 3; j++)
        {
            var voltage = new[] { 59.9m, 60m, 60.1m }[j]; var passed = expected[j];
            yield return Scenario("N" + (++i).ToString("00"), "数值比较_" + comparison + "_" + voltage, "Physical comparison at one DBC step below / equal / above", Rule() with { Target = Number(Voltage, 60, comparison) },
                [Status(.99m, false, "false"), Pack(.995m, voltage, "target"), Status(1, true, "enter")],
                [new(passed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation, passed ? "IMMEDIATE_TARGET_MATCHED" : "IMMEDIATE_TARGET_MISMATCHED", 1, "enter", 1, "target", voltage, Age: 5)]);
        }
        i = 0;
        foreach (var comparison in new[] { TestComparison.Equal, TestComparison.NotEqual })
        for (var j = 0; j < 5; j++)
        {
            var voltage = new[] { 59.8m, 59.9m, 60m, 60.1m, 60.2m }[j];
            var equalExpected = new[] { false, true, true, true, false }[j]; var passed = comparison == TestComparison.Equal ? equalExpected : !equalExpected;
            yield return Scenario("T" + (++i).ToString("00"), "正负0.1V容差_" + comparison + "_" + voltage, "Exact decimal tolerance endpoints and outside", Rule() with
                { Target = Number(Voltage, 60, comparison) with { Tolerance = TestOperand.Numeric(.1) } },
                [Status(.99m, false, "false"), Pack(.995m, voltage, "target"), Status(1, true, "enter")],
                [new(passed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation, passed ? "IMMEDIATE_TARGET_MATCHED" : "IMMEDIATE_TARGET_MISMATCHED", 1, "enter", 1, "target", voltage)]);
        }
        i = 0;
        foreach (var current in new[] { -5.1m, -5m, -4.9m })
        {
            var passed = new[] { true, true, false }[i];
            yield return Scenario("S0" + ++i, "带符号电流边界_" + current, "Signed little-endian 16-bit current and 0.1 scaling", Rule() with { Target = Number(Current, -5, TestComparison.LessOrEqual) },
                [Status(.99m, false, "false"), Pack(.995m, 60, "target", current), Status(1, true, "enter")],
                [new(passed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation, passed ? "IMMEDIATE_TARGET_MATCHED" : "IMMEDIATE_TARGET_MISMATCHED", 1, "enter", 1, "target", current)]);
        }
        yield return Scenario("S04", "温度负40偏移", "Raw 65 is physical 25 degC", Rule() with { Target = Number(Temperature, 25) },
            [Status(.99m, false, "false"), Temp(.995m, 50, "target"), Status(1, true, "enter")], [Pass(value: 25) with { Raw = 65 }]);
        yield return Scenario("S05", "枚举不等于", "Compare raw enum code with the actual DBC mapping", Rule() with { Target = Enum(Mos, 0, "OFF", TestComparison.NotEqual) },
            [Status(.99m, false, "false"), Status(1, true, "enter", mos: true)], [Pass("enter", 1) with { Raw = 1 }]);
        yield return Scenario("S06", "相同信号名不同报文不串值", "0x111 voltage must not borrow 0x101 voltage", Rule() with { Target = Number(VoltageB, 60) },
            [Status(.99m, false, "false"), Pack(.994m, 45, "other-pack", id: 0x111), Pack(.995m, 60, "first-pack"), Status(1, true, "enter")],
            [new(ProtocolAssertionVerdict.Violation, "IMMEDIATE_TARGET_MISMATCHED", 1, "enter", 1, "other-pack", 45)]);
        i = 0;
        foreach (var voltage in new[] { 59.9m, 60m, 60.1m })
        {
            var entered = new[] { false, false, true }[i];
            yield return Scenario("X0" + ++i, "阈值条件进入_" + voltage, "Greater-than trigger must cross the threshold", Rule() with { Trigger = Number(Voltage, 60, TestComparison.Greater), Target = Enum(Mos, 1, "ON") },
                [Status(.98m, false, "target", mos: true), Pack(.99m, 60, "false"), Pack(1, voltage, "enter")], entered ? [Pass(value: 1) with { Raw = 1, Age = 20 }] : []);
        }
    }

    private static IEnumerable<GreenwayScenario> Preconditions()
    {
        var rule = Rule() with { Preconditions = [Enum(Lock, 1, "Locked"), Number(Soc, 20, TestComparison.GreaterOrEqual)] };
        yield return Scenario("P01", "两个AND前置均成立", "Both enum and numeric preconditions must hold", rule,
            [Locked(.98m, true, "gate"), Status(.99m, false, "false"), Temp(.993m, 50, "soc"), Pack(.995m, 60, "target"), Status(1, true, "enter")],
            [Pass() with { PreconditionKeys = ["gate", "soc"], PreconditionValues = [1, 50] }]);
        yield return Scenario("P02", "前置明确为假是不适用", "A false precondition is not a target failure", rule,
            [Locked(.98m, false, "gate"), Status(.99m, false, "false"), Temp(.993m, 50, "soc"), Pack(.995m, 60, "target"), Status(1, true, "enter")],
            [new(ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", 1, "enter", 1, "target", 60, PreconditionKeys: ["gate", "soc"], PreconditionValues: [0, 50])]);
        yield return Scenario("P03", "缺前置数据无法判定", "Missing lock data is unknown, not false", rule,
            [Status(.99m, false, "false"), Temp(.993m, 50, "soc"), Pack(.995m, 60, "target"), Status(1, true, "enter")],
            [new(ProtocolAssertionVerdict.Indeterminate, "PRECONDITION_UNKNOWN", 1, "enter", 1, "target", 60)]);
        yield return Scenario("P04", "有效假优先于另一前置未知", "Known false proves non-applicability", rule,
            [Locked(.98m, false, "gate"), Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter")],
            [new(ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", 1, "enter", 1, "target", 60)]);
        yield return Scenario("P05", "消除抖动期间前置仍冻结在t0", "Later false gates do not rewrite t0 evidence", rule with { HoldMilliseconds = TestOperand.Numeric(20) },
            [Locked(.98m, true, "gate"), Status(.99m, false, "false"), Temp(.993m, 50, "soc"), Pack(.995m, 60, "target"), Status(1, true, "enter"),
                Locked(1.01m, false, "later-gate"), Temp(1.011m, 10, "later-soc"), Tick(1.02m)],
            [Pass(observed: 1.02m) with { Confirmation = 1.02m, PreconditionKeys = ["gate", "soc"], PreconditionValues = [1, 50] }]);
    }

    private static IEnumerable<GreenwayScenario> SourceCases()
    {
        var rule = Rule() with { Trigger = Enum(Permit, 0, PermitText), Target = Enum(Mos, 1, "ON") };
        yield return Scenario("F01", "即时同时间先到目标可用", "Already observed data at t0 is usable", rule,
            [Allowed(.99m, false, "false"), Status(1, false, "target", mos: true), Allowed(1, true, "enter")], [Pass(value: 1) with { Raw = 1, Age = 0 }]);
        yield return Scenario("F02", "即时同时间后到目标不回填", "No future source-order sample can repair the immediate verdict", rule,
            [Allowed(.99m, false, "false"), Status(.995m, false, "old"), Allowed(1, true, "enter"), Status(1, false, "future", mos: true)],
            [new(ProtocolAssertionVerdict.Violation, "IMMEDIATE_TARGET_MISMATCHED", 1, "enter", 1, "old", 0, Age: 5)]);
        yield return Scenario("F03", "缺目标数据", "No target sample is not a protocol mismatch", Rule(),
            [Status(.99m, false, "false"), Status(1, true, "enter")], [new(ProtocolAssertionVerdict.Indeterminate, "TARGET_NO_SAMPLE", 1, "enter", 1)]);
        yield return Scenario("F04", "短负载无法解码目标", "A valid ASC frame can still lack the target bits", Rule(),
            [Status(.99m, false, "false"), new(.995m, 0x101, [0x58], "target"), Status(1, true, "enter")],
            [new(ProtocolAssertionVerdict.Indeterminate, "DECODE_INVALID", 1, "enter", 1, "target")]);
    }

    private static IEnumerable<GreenwayScenario> ParameterCases()
    {
        yield return Scenario("A01", "数值参数含物理单位", "Number parameter is a physical voltage", Rule() with { Target = Rule().Target with { Value = TestOperand.Reference("MinimumVoltage") } },
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter")], [Pass()], parameters:
            [new() { Name = "MinimumVoltage", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(60), Minimum = 0, Maximum = 100 }]);
        yield return Scenario("A02", "时长参数用于消除抖动", "Duration parameter is measured in ms", Rule() with { HoldMilliseconds = TestOperand.Reference("DebounceMs") },
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Tick(1.02m)], [Pass(observed: 1.02m) with { Confirmation = 1.02m }], parameters:
            [new() { Name = "DebounceMs", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(20), Minimum = 0, Maximum = 100 }]);
        yield return Scenario("A03", "DBC枚举参数", "Enum parameter binds a specific signal", Rule() with { Target = Enum(Mos, 1, "ON") with { Value = TestOperand.Reference("ExpectedMos") } },
            [Status(.99m, false, "false"), Status(1, true, "enter", mos: true)], [Pass("enter", 1) with { Raw = 1 }], parameters:
            [new() { Name = "ExpectedMos", Type = TestParameterType.DbcEnum, EnumSignal = Mos, DefaultValue = TestOperand.Enum(1, "ON") }]);
    }
}
