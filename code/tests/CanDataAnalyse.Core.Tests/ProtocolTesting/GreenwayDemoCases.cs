using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

internal sealed record GreenwayDemoRule(string Code, string Feature, Guid RuleId, IReadOnlyList<GreenwayExpected> Expected, IReadOnlyList<GreenwayAudit> Audits, bool Enabled = true);
internal sealed record GreenwayDemo(TestCaseDefinition Definition, IReadOnlyList<GreenwayFrame> Frames, IReadOnlyList<GreenwayDemoRule> Rules);

internal static partial class GreenwaySamples
{
    public static GreenwayDemo Demo()
    {
        var frames = new List<GreenwayFrame>(); var rules = new List<TestRuleDefinition>(); var expectations = new List<GreenwayDemoRule>();
        var minimum = Number(Voltage, 60, TestComparison.GreaterOrEqual) with { Value = TestOperand.Reference("MinimumVoltage") };
        var mosParameter = Enum(Mos, 1, "ON") with { Value = TestOperand.Reference("ExpectedMos") };
        string Key(int phase, string key) => phase.ToString("00") + "/" + key;
        void Frame(int phase, GreenwayFrame frame) => frames.Add(frame with { Key = Key(phase, frame.Key) });
        TestRuleDefinition StageRule(int phase, TestSignalCondition? target = null) => Rule() with { Trigger = Number(Stage, phase), Target = target ?? Rule().Target };
        void Add(string code, string name, string feature, TestRuleDefinition rule, GreenwayExpected[] expected, GreenwayAudit[]? audits = null)
        {
            var id = Identity("demo/" + code);
            rules.Add(rule with { Id = id, Name = code + " / " + name, Description = feature + "。预期故意包含失败/未知，不是真实车辆结论。" });
            expectations.Add(new(code, feature, id, expected, audits ?? [], rule.Enabled));
        }
        GreenwayExpected Immediate(int phase, decimal value = 60, ProtocolAssertionVerdict verdict = ProtocolAssertionVerdict.Pass,
            string reason = "IMMEDIATE_TARGET_MATCHED", string target = "target") => new(verdict, reason, phase, Key(phase, "enter"), phase, Key(phase, target), value);
        void Start(int phase, GreenwayFrame target, bool baseline = true)
        {
            if (baseline) Frame(phase, Index(phase - .01m, 0, "false", code: 0));
            Frame(phase, target); Frame(phase, Index(phase, (byte)phase, "enter"));
        }

        Start(1, Pack(.995m, 60, "target"), baseline: false);
        Add("01A", "起点已成立立即触发", "初始真也检查；33秒重入再检查", StageRule(1, minimum) with { InitialCondition = TestInitialConditionHandling.TriggerIfAlreadyTrue },
            [Immediate(1), new(ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 33, Key(33, "enter"), 33, Key(33, "target"), 60)]);
        Add("01B", "起点先退出再进入", "初始真不触发，33秒重入才触发", StageRule(1, minimum),
            [new(ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 33, Key(33, "enter"), 33, Key(33, "target"), 60)]);
        Frame(1, Index(1.03m, 0, "exit", code: 0));

        var comparisons = new[] { TestComparison.Equal, TestComparison.NotEqual, TestComparison.Greater, TestComparison.GreaterOrEqual, TestComparison.Less, TestComparison.LessOrEqual };
        var voltages = new[] { 60m, 59.9m, 60.1m, 60m, 59.9m, 60m };
        for (var i = 0; i < comparisons.Length; i++)
        {
            var phase = i + 2; Start(phase, Pack(phase - .005m, voltages[i], "target"));
            Add(phase.ToString("00"), "数值比较 " + comparisons[i], "六种数值比较，输入为0.1V缩放后的物理值", StageRule(phase, Number(Voltage, 60, comparisons[i])), [Immediate(phase, voltages[i])]);
        }
        for (var phase = 8; phase <= 9; phase++)
        {
            var value = phase == 8 ? 60.1m : 60.2m; Start(phase, Pack(phase - .005m, value, "target"));
            Add(phase.ToString("00"), phase == 8 ? "等于的容差端点" : "不等于超过容差", "容差参数0.1V；闭区间端点和区间外", StageRule(phase,
                Number(Voltage, 60, phase == 8 ? TestComparison.Equal : TestComparison.NotEqual) with { Tolerance = TestOperand.Reference("VoltageTolerance") }), [Immediate(phase, value)]);
        }
        Start(10, Pack(9.995m, 60, "target", current: -5.1m));
        Add("10", "带符号电流", "16bit补码和0.1A缩放：-5.1A小于等于-5A", StageRule(10, Number(Current, -5, TestComparison.LessOrEqual)), [Immediate(10, -5.1m)]);
        Start(11, Temp(10.995m, 50, "target"));
        Add("11", "温度偏移", "原始65经offset=-40得到25degC", StageRule(11, Number(Temperature, 25)), [Immediate(11, 25)]);
        Start(12, Status(11.995m, false, "target", mos: true));
        Add("12", "DBC枚举参数", "ExpectedMos绑定0x201的ChargeMosStatus，默认ON", StageRule(12, mosParameter), [Immediate(12, 1) with { Raw = 1 }]);

        Start(13, Status(12.995m, false, "target")); Frame(13, Status(13.05m, false, "response", mos: true));
        Add("13", "限时收到期望值", "期限参数50ms，恰好截止收到也通过", Response(StageRule(13)) with { ResponseMilliseconds = TestOperand.Reference("ResponseMs") },
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 13, Key(13, "enter"), 13.05m, Key(13, "response"), 1, Deadline: 13.05m)]);
        Start(14, Status(13.995m, false, "target")); Frame(14, Status(14.01m, false, "response", mos: true));
        Add("14", "限时进入期望值", "有效OFF基线到新的ON真实采样", Response(StageRule(14), TestResponseSatisfaction.EnterExpectedValue),
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_ENTERED", 14, Key(14, "enter"), 14.01m, Key(14, "response"), 1, Deadline: 14.05m)]);
        Start(15, Status(14.995m, false, "target")); Frame(15, Status(15, false, "response", mos: true));
        Add("15", "零期限与同时间源顺序", "同时间但在触发之后的新响应可用", Response(StageRule(15), ms: 0),
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 15, Key(15, "enter"), 15, Key(15, "response"), 1, Deadline: 15)]);

        foreach (var phase in new[] { 16, 17 })
        {
            Start(phase, Pack(phase - .005m, 60, "target")); var exit = phase + (phase == 16 ? .019999m : .02m);
            Frame(phase, Index(exit, 0, "exit", code: 0));
            Add(phase.ToString("00"), phase == 16 ? "消除抖动短脉冲" : "消除抖动恰好20ms", "Window20Ms时长参数；t0与确认时刻分离", StageRule(phase) with { HoldMilliseconds = TestOperand.Reference("Window20Ms") },
                phase == 16 ? [] : [Immediate(phase) with { Observation = exit, Confirmation = exit }],
                phase == 16 ? [new(ProtocolTriggerAuditKind.ShortPulse, "HOLD_SHORT_PULSE", phase, exit, Key(phase, "enter"))] : []);
        }
        foreach (var phase in new[] { 18, 19 })
        {
            Start(phase, Pack(phase - .005m, 60, "target")); Frame(phase, Pack(phase + .02m, phase == 18 ? 59.9m : 60, "endpoint"));
            Add(phase.ToString("00"), phase == 18 ? "连续保持结束点坏值" : "连续保持成功", "B连续20ms，结束点也检查；不与A的消除抖动混淆", StageRule(phase) with
                { AssertionMode = TestAssertionMode.ContinuousHold, ContinuousMilliseconds = TestOperand.Reference("Window20Ms") },
                [new(phase == 18 ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass,
                    phase == 18 ? "CONTINUOUS_HOLD_MISMATCHED" : "CONTINUOUS_HOLD_COMPLETED", phase, Key(phase, "enter"), phase + .02m, Key(phase, "endpoint"), phase == 18 ? 59.9m : 60, Deadline: phase + .02m)]);
        }
        foreach (var phase in new[] { 20, 21 })
        {
            Frame(phase, Index(phase - .01m, 0, "false", code: 0)); Frame(phase, Index(phase, (byte)phase, "enter", code: 1));
            if (phase == 21) Frame(phase, Index(phase + .01m, (byte)phase, "bad", code: 0));
            Frame(phase, Index(phase + .03m, 0, "exit", code: 0));
            Add(phase.ToString("00"), phase == 20 ? "持续约束同帧退出优先" : "持续约束先违例后退出", "同报文SNFrameIndex作为A、SNCode作为B，示例阶段信号并非真实业务约束", StageRule(phase, Number(SnCode, 1)) with { AssertionMode = TestAssertionMode.ContinuousConstraint },
                [new(phase == 20 ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation,
                    phase == 20 ? "CONSTRAINT_CONDITION_EXITED" : "CONSTRAINT_TARGET_MISMATCHED", phase, Key(phase, "enter"), phase + (phase == 20 ? .03m : .01m), Key(phase, phase == 20 ? "enter" : "bad"), phase == 20 ? 1 : 0)]);
        }
        Start(22, Status(21.995m, false, "target")); Frame(22, Index(22.01m, 0, "exit", code: 0));
        Frame(22, Index(22.02m, 22, "again")); Frame(22, Status(22.06m, false, "response", mos: true));
        foreach (var policy in new[] { TestRetriggerPolicy.Independent, TestRetriggerPolicy.IgnoreOverlap, TestRetriggerPolicy.Restart })
        {
            var code = policy == TestRetriggerPolicy.Independent ? "22A" : policy == TestRetriggerPolicy.IgnoreOverlap ? "22B" : "22C";
            var old = new GreenwayExpected(policy == TestRetriggerPolicy.Restart ? ProtocolAssertionVerdict.Replaced : ProtocolAssertionVerdict.Violation,
                policy == TestRetriggerPolicy.Restart ? "RESPONSE_REPLACED" : "RESPONSE_TIMEOUT", 22, Key(22, "enter"), policy == TestRetriggerPolicy.Restart ? 22.02m : 22.05m, Key(22, "target"), 0, Deadline: 22.05m);
            var next = new GreenwayExpected(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 22.02m, Key(22, "again"), 22.06m, Key(22, "response"), 1, Deadline: 22.07m);
            Add(code, "重触发 " + policy, "第一个截止22.05s，第二个22.07s，响应22.06s", Response(StageRule(22), retrigger: policy) with { ResponseMilliseconds = TestOperand.Reference("ResponseMs") },
                policy == TestRetriggerPolicy.IgnoreOverlap ? [old] : [old, next], policy == TestRetriggerPolicy.IgnoreOverlap ? [new(ProtocolTriggerAuditKind.OverlapIgnored, "RESPONSE_OVERLAP_IGNORED", 22.02m, 22.02m, Key(22, "again"))] : []);
        }
        var gates = new[] { Enum(Lock, 1, "Locked"), Number(Soc, 20, TestComparison.GreaterOrEqual) };
        foreach (var phase in new[] { 23, 24, 25 })
        {
            if (phase != 25) Frame(phase, Locked(phase - .02m, phase == 23, "gate"));
            Frame(phase, Temp(phase - .015m, 50, "soc")); Start(phase, Pack(phase - .005m, 60, "target"));
            Add(phase.ToString("00"), phase == 23 ? "AND前置全部成立" : phase == 24 ? "前置不适用" : "前置过期无法判定", "Locked且SOC至少20；不适用与无法判定分开", StageRule(phase) with { Preconditions = gates },
                [Immediate(phase, verdict: phase == 23 ? ProtocolAssertionVerdict.Pass : phase == 24 ? ProtocolAssertionVerdict.NotApplicable : ProtocolAssertionVerdict.Indeterminate,
                    reason: phase == 23 ? "IMMEDIATE_TARGET_MATCHED" : phase == 24 ? "PRECONDITION_FALSE" : "PRECONDITION_UNKNOWN")]);
        }
        Start(26, Pack(25.98m, 60, "target"));
        Add("26", "手动有效期20ms", "目标采样恰好20ms仍有效", StageRule(26, Manual(Rule().Target, 20)), [Immediate(26) with { Age = 20 }]);
        Start(27, Pack(26.949999m, 60, "target"));
        Add("27", "自动50ms超龄", "0x101周期50ms，超出1us不可沿用", StageRule(27), [Immediate(27, verdict: ProtocolAssertionVerdict.Indeterminate, reason: "DATA_EXPIRED") with { Age = 50.001m }]);
        Frame(28, Pack(27.994m, 45, "other", id: 0x111)); Start(28, Pack(27.995m, 60, "target"));
        Add("28", "双电池同名信号隔离", "0x111是45V，不能串用0x101的60V", StageRule(28, Number(VoltageB, 60)), [Immediate(28, 45, ProtocolAssertionVerdict.Violation, "IMMEDIATE_TARGET_MISMATCHED", "other")]);
        Start(29, Pack(28.995m, 60, "target"));
        Add("29", "未触发示例", "条件为SNFrameIndex=99，日志从未进入99", StageRule(99), []);
        Start(30, Pack(29.995m, 59.9m, "target"));
        Add("30", "零容差违例", "59.9V不等于60V，不靠显示舍入通过", StageRule(30, Number(Voltage, 60)), [Immediate(30, 59.9m, ProtocolAssertionVerdict.Violation, "IMMEDIATE_TARGET_MISMATCHED")]);

        Frame(31, Index(30.99m, 31, "stage")); Frame(31, Allowed(30.995m, false, "false")); Frame(31, Status(30.997m, false, "target"));
        Frame(31, Allowed(31, true, "enter")); Frame(31, Status(31.03m, false, "response", mos: true));
        Frame(32, Index(31.99m, 32, "stage")); Frame(32, Allowed(31.995m, false, "false")); Frame(32, Pack(31.997m, 59.9m, "target")); Frame(32, Allowed(32, true, "enter"));
        Add("31", "真实充电枚举关联示例", "0x501允许充电后50ms内0x201充电MOS出现ON，附阶段前置以隔离教学片段",
            Response(Rule() with { Trigger = Enum(Permit, 0, PermitText) }) with { Preconditions = [Number(Stage, 31)] },
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 31, Key(31, "enter"), 31.03m, Key(31, "response"), 1, Deadline: 31.05m),
                new(ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", 32, Key(32, "enter"), 32)]);
        Add("32", "数值参数与本次覆盖", "MinimumVoltage默认60V时59.9V违例；本次覆盖59.9V后此项通过，定义不改变",
            Rule() with { Trigger = Enum(Permit, 0, PermitText), Target = minimum, Preconditions = [Number(Stage, 32)] },
            [new(ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", 31, Key(31, "enter"), 31),
                new(ProtocolAssertionVerdict.Violation, "IMMEDIATE_TARGET_MISMATCHED", 32, Key(32, "enter"), 32, Key(32, "target"), 59.9m)]);
        Frame(33, Index(32.99m, 0, "false", code: 0)); Frame(33, Pack(32.995m, 60, "target")); Frame(33, Index(33, 1, "enter")); Frame(33, Tick(33.02m));
        Frame(34, Locked(33.98m, true, "gate")); Frame(34, Temp(33.985m, 50, "soc")); Start(34, Status(33.995m, false, "target"));
        Frame(34, Status(34.01m, false, "response", mos: true)); Frame(34, Locked(34.015m, false, "later-gate")); Frame(34, Tick(34.02m));
        Add("34", "消除抖动与限时响应衔接", "20ms消抖确认前10ms已响应；原始t0开窗，前置仍冻结", Response(StageRule(34)) with
            { HoldMilliseconds = TestOperand.Reference("Window20Ms"), Preconditions = gates },
            [new(ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 34, Key(34, "enter"), 34.01m, Key(34, "response"), 1, Confirmation: 34.02m, Deadline: 34.05m,
                PreconditionKeys: [Key(34, "gate"), Key(34, "soc")], PreconditionValues: [1, 50])]);
        Start(35, Pack(34.995m, 60, "target")); Frame(35, Tick(35.02m));
        Add("35", "主触发引用数值参数", "TriggerStage默认35，演示主触发值引用参数而非字面值", StageRule(35) with
            { Trigger = Number(Stage, 35) with { Value = TestOperand.Reference("TriggerStage") } }, [Immediate(35)]);
        Add("98", "禁用规则", "不会参与执行或汇总", StageRule(98) with { Enabled = false }, []);

        return new(new() { Id = Identity("demo"), Name = "Greenway 协议测试 - 综合示例", UserVersion = "1.0",
            Description = "全部为虚构教学数据，故意包含违例、未知和不适用。SNFrameIndex用作教学阶段编号，不代表客户新增协议要求。详见README和Expected.json。",
            Dbc = new(DbcName, DbcSha, DbcName), EvidenceBeforeMilliseconds = 10, EvidenceAfterMilliseconds = 20, Rules = rules.AsReadOnly(),
            Parameters = [new() { Name = "MinimumVoltage", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(60), Minimum = 0, Maximum = 100, Description = "覆盖成59.9V，观察第32项由违例变通过" },
                new() { Name = "VoltageTolerance", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(.1), Minimum = 0, Maximum = 1, Description = "第08/09项共用的物理电压容差" },
                new() { Name = "ResponseMs", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(50), Minimum = 0, Maximum = 500, Description = "第13/22项响应期限，单位ms" },
                new() { Name = "Window20Ms", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(20), Minimum = 1, Maximum = 100, Description = "演示时长复用；消除抖动和目标连续保持的语义仍不同" },
                new() { Name = "ExpectedMos", Type = TestParameterType.DbcEnum, EnumSignal = Mos, DefaultValue = TestOperand.Enum(1, "ON"), Description = "第12项目标枚举，绑定0x201的BMS_ChargeMosStatus" },
                new() { Name = "TriggerStage", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(35), Minimum = 0, Maximum = 255, Description = "第35项主触发阶段编号，演示触发值参数引用" }] },
            frames.Select((frame, index) => (frame, index)).OrderBy(row => row.frame.Time).ThenBy(row => row.index).Select(row => row.frame).ToArray(), expectations.AsReadOnly());
    }
}
