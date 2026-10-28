using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

internal static partial class GreenwaySamples
{
    public static IEnumerable<GreenwayScenario> Boundaries() => EdgeCases().Concat(TimeCases()).Concat(ValueCases());
    private static IEnumerable<GreenwayScenario> EdgeCases()
    {
        var basic = Rule();
        yield return Scenario("E01", "起点已成立忽略", "Initial false-to-true observation is required", basic,
            [Pack(.995m, 60, "target"), Status(1, true, "enter"), Status(1.01m, true, "still")], []);
        yield return Scenario("E02", "起点已成立触发", "Initial true is a trigger", basic with { InitialCondition = TestInitialConditionHandling.TriggerIfAlreadyTrue },
            [Pack(.995m, 60, "target"), Status(1, true, "enter"), Status(1.01m, true, "still")], [Pass()]);
        yield return Scenario("E03", "持续为真不重复触发", "One entry, not one instance per frame", basic,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Status(1.01m, true, "still"), Status(1.02m, true, "still2")], [Pass()]);
        yield return Scenario("E04", "下降沿由条件进入表达", "Charging to No Charge is entry into the OFF condition", basic with { Trigger = Enum(Charge, 0, "No Charge") },
            [Status(.99m, true, "false"), Pack(.995m, 60, "target"), Status(1, false, "enter")], [Pass()]);
        yield return Scenario("E05", "明确退出后再次进入", "A later entry creates an independent new check", basic,
            [Status(.99m, false, "false"), Pack(.995m, 60, "target"), Status(1, true, "enter"), Status(1.01m, false, "exit"), Status(1.02m, true, "again")],
            [Pass(), Pass(trigger: 1.02m, enter: "again")]);
        yield return Scenario("E06", "同时间先假后真", "Preserve original record order", basic,
            [Pack(.995m, 60, "target"), Status(1, false, "false"), Status(1, true, "enter")], [Pass()]);
        yield return Scenario("E07", "同时间先真后假", "Later false cannot retroactively invent an earlier entry", basic,
            [Pack(.995m, 60, "target"), Status(1, true, "enter"), Status(1, false, "false")], []);
        yield return Scenario("E08", "同报文目标同步解码", "Decode all signals in a frame before evaluating", basic with { Target = Enum(Mos, 1, "ON") },
            [Status(.99m, false, "false"), Status(1, true, "enter", mos: true)], [Pass("enter", 1) with { Raw = 1, Age = 0 }]);
    }
}
