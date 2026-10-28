# Greenway 协议测试综合示例

**全部数据为虚构，只用于离线回放，不能当作客户协议新增的验收规则或真实 BMS 测量结果。**

## 操作步骤

1. 在软件的“协议测试”窗口打开 `Greenway_AllFeatures.cantest.json`。
2. 将本文件夹的 DBC 和 ASC 一起拖入窗口；确认载入的是这份原始 DBC。
3. 校验后运行，先不覆盖参数。总体应为“不通过”：下面故意包含违例，不表示软件测试失败。
4. 核对规则、实例与触发审计；使用 `Expected.json` 和 `Frames.json` 查预期原因、时间及 ASC/CSV 行号。
5. 再运行一次，仅把 `MinimumVoltage` 覆盖为 `59.9` V。第32项在32秒由违例变通过；用例默认值保持60V，总体仍有其他故意违例。
6. 要体验 CSV，把输入换成 `Greenway_AllFeatures.csv`，并选择同目录 `.cantemplate`。判定应与 ASC 一致，行号因表头不同而不同。

`RunOverrides.json` 是填写参考，不是当前界面提供的覆盖文件导入入口。运行结果保存在独立结果目录，可重新打开；不要把结果写回用例定义。

## 读图与演示阶段

- 时间约1～35秒；ASC日历头固定为2026-10-15 12:00:00，行首是非累计的相对秒数。
- `0x601 / BMS_SNFrameIndex` 在本样本中作为阶段编号，只用于隔离教学片段；不是建议在真实业务中用序列号帧触发充电检查。
- 大多数规则按阶段编号触发；第31/32项另外演示真实充电许可枚举与MOS/电压关联，阶段前置用于隔离片段，所以会有预期的“不适用”实例。
- 第34项演示消抖确认前已响应且前置冻结；第35项演示主触发值引用数值参数。
- 禁用规则不执行；第29项从未进入99，应该显示“未触发”；第16项短脉冲只产生触发审计，不建立目标断言。
- 50ms、100ms、500ms等自动有效期来自这份DBC；第26项演示手动20ms，第27项故意超过自动50ms。不能把数据有效期当响应期限。

## 功能与人工预期

| 编号 | 功能 | 默认实例预期 | 审计 |
| --- | --- | --- | --- |
| 01A | 初始真也检查；33秒重入再检查 | 1s: Pass / IMMEDIATE_TARGET_MATCHED；33s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 01B | 初始真不触发，33秒重入才触发 | 33s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 02 | 六种数值比较，输入为0.1V缩放后的物理值 | 2s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 03 | 六种数值比较，输入为0.1V缩放后的物理值 | 3s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 04 | 六种数值比较，输入为0.1V缩放后的物理值 | 4s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 05 | 六种数值比较，输入为0.1V缩放后的物理值 | 5s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 06 | 六种数值比较，输入为0.1V缩放后的物理值 | 6s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 07 | 六种数值比较，输入为0.1V缩放后的物理值 | 7s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 08 | 容差参数0.1V；闭区间端点和区间外 | 8s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 09 | 容差参数0.1V；闭区间端点和区间外 | 9s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 10 | 16bit补码和0.1A缩放：-5.1A小于等于-5A | 10s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 11 | 原始65经offset=-40得到25degC | 11s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 12 | ExpectedMos绑定0x201的ChargeMosStatus，默认ON | 12s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 13 | 期限参数50ms，恰好截止收到也通过 | 13s: Pass / RESPONSE_EXPECTED_RECEIVED |  |
| 14 | 有效OFF基线到新的ON真实采样 | 14s: Pass / RESPONSE_EXPECTED_ENTERED |  |
| 15 | 同时间但在触发之后的新响应可用 | 15s: Pass / RESPONSE_EXPECTED_RECEIVED |  |
| 16 | Window20Ms时长参数；t0与确认时刻分离 | 未触发 / 无目标断言 | ShortPulse / HOLD_SHORT_PULSE |
| 17 | Window20Ms时长参数；t0与确认时刻分离 | 17s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 18 | B连续20ms，结束点也检查；不与A的消除抖动混淆 | 18s: Violation / CONTINUOUS_HOLD_MISMATCHED |  |
| 19 | B连续20ms，结束点也检查；不与A的消除抖动混淆 | 19s: Pass / CONTINUOUS_HOLD_COMPLETED |  |
| 20 | 同报文SNFrameIndex作为A、SNCode作为B，示例阶段信号并非真实业务约束 | 20s: Pass / CONSTRAINT_CONDITION_EXITED |  |
| 21 | 同报文SNFrameIndex作为A、SNCode作为B，示例阶段信号并非真实业务约束 | 21s: Violation / CONSTRAINT_TARGET_MISMATCHED |  |
| 22A | 第一个截止22.05s，第二个22.07s，响应22.06s | 22s: Violation / RESPONSE_TIMEOUT；22.02s: Pass / RESPONSE_EXPECTED_RECEIVED |  |
| 22B | 第一个截止22.05s，第二个22.07s，响应22.06s | 22s: Violation / RESPONSE_TIMEOUT | OverlapIgnored / RESPONSE_OVERLAP_IGNORED |
| 22C | 第一个截止22.05s，第二个22.07s，响应22.06s | 22s: Replaced / RESPONSE_REPLACED；22.02s: Pass / RESPONSE_EXPECTED_RECEIVED |  |
| 23 | Locked且SOC至少20；不适用与无法判定分开 | 23s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 24 | Locked且SOC至少20；不适用与无法判定分开 | 24s: NotApplicable / PRECONDITION_FALSE |  |
| 25 | Locked且SOC至少20；不适用与无法判定分开 | 25s: Indeterminate / PRECONDITION_UNKNOWN |  |
| 26 | 目标采样恰好20ms仍有效 | 26s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 27 | 0x101周期50ms，超出1us不可沿用 | 27s: Indeterminate / DATA_EXPIRED |  |
| 28 | 0x111是45V，不能串用0x101的60V | 28s: Violation / IMMEDIATE_TARGET_MISMATCHED |  |
| 29 | 条件为SNFrameIndex=99，日志从未进入99 | 未触发 / 无目标断言 |  |
| 30 | 59.9V不等于60V，不靠显示舍入通过 | 30s: Violation / IMMEDIATE_TARGET_MISMATCHED |  |
| 31 | 0x501允许充电后50ms内0x201充电MOS出现ON，附阶段前置以隔离教学片段 | 31s: Pass / RESPONSE_EXPECTED_RECEIVED；32s: NotApplicable / PRECONDITION_FALSE |  |
| 32 | MinimumVoltage默认60V时59.9V违例；本次覆盖59.9V后此项通过，定义不改变 | 31s: NotApplicable / PRECONDITION_FALSE；32s: Violation / IMMEDIATE_TARGET_MISMATCHED |  |
| 34 | 20ms消抖确认前10ms已响应；原始t0开窗，前置仍冻结 | 34s: Pass / RESPONSE_EXPECTED_RECEIVED |  |
| 35 | TriggerStage默认35，演示主触发值引用参数而非字面值 | 35s: Pass / IMMEDIATE_TARGET_MATCHED |  |
| 98 | 不会参与执行或汇总 | 禁用，不执行 |  |

## 范围说明

覆盖当前可执行的四种判定、两种响应满足方式、三种重触发、两种初始处理、数值/枚举及六种数值比较、容差、AND前置、自动/手动有效期、三类参数及覆盖、禁用/未触发与证据定位。

不以这个综合输入替代独立边界验证。未开放的区间比较、额外触发方式、手动0ms有效期、连续时长0、非零防抖与持续类/忽略重叠/重新计时组合仍不可运行；在线、主动发送、完整PDF/Excel报告也不属于本示例。Greenway本文件没有对应可用信号的“无周期回退”例子，不能为演示而改动原DBC；回退100ms沿用已有专项验证。

