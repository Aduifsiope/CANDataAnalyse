# 协议测试用例编写规范（M24 / M25，FormatVersion 1）

> 2026-11-04 M26 范围变更：后续产品协议测试仅在线，参数注入与实时判定共同使用，不再提供离线执行。本指南是已实现 V1 格式及历史 M24/M25 的兼容说明；其中离线运行内容不是 M26 产品要求。新增注入用例参考 [M26 在线注入用例设计](m26-online-injection-case-design.md)，其新格式尚待冻结，不能把草拟字段写进 V1 JSON。

适用范围：离线 ASC/CSV 回放和 M25 在线被动测试共用的用例。本文规定正式编辑器与执行器共用的格式及语义，不是新的测试引擎。AI 生成的用例与人工用例走同一执行路径；在线通道及运行时长等属于运行配置，不增加用例 JSON 字段。

## 目录

1. 编写流程与输入材料
2. 文件结构与身份
3. 信号、比较与数据有效期
4. 触发、消抖与前置条件
5. 四种判定方式及再次触发
6. 命名参数与运行覆盖
7. 结果、证据与当前限制
8. 完整可校验示例
9. 独立边界验证与交付清单

## 1. 编写流程与输入材料

1. 获取实际 DBC、协议条款、日志格式说明；不要从截图猜信号定义。
2. 建立规则表：需求来源、主触发 A、前置条件、目标 B、比较与单位、判定方式、时长、有效期、预期结论。
3. 未明确的协议含义先列问题，不能自行增加“A 必须一直成立”等条件。约定未指定时使用下面的产品默认值，并明确记录假设。
4. 确认规则表后生成 `.cantest.json`，另行制作独立合成日志和人工预期。
5. 在正式编辑器打开、校验、运行；逐项复核结果及原始行。AI 不能仅凭静态阅读声称执行通过。

## 2. 文件结构与身份

- UTF-8 JSON（可有 BOM）。禁止注释、尾逗号、重复键、未知字段；键名和枚举代码区分大小写，枚举必须用下文字符串，不能填整数或中文界面名称。
- 顶层字段如下。为便于审查，建议显式填写执行语义字段，不依赖省略默认值。

| 字段 | 类型 / 默认值 | 约束及意义 |
| --- | --- | --- |
| `FormatVersion` | 整数，必须显式填 `1` | 格式版本，不是用户版本 |
| `Id` | 必填 GUID 字符串 | 非空，用例身份 |
| `Name` | 字符串 | 非空，用例名称 |
| `Description` | 字符串，默认 `""` | 需求来源及说明，不改变判定 |
| `UserVersion` | 字符串，默认 `"1.0"` | 非空，由用户维护 |
| `Dbc` | 对象 | 运行时必须有效，见下文 |
| `EvidenceBeforeMilliseconds` / `EvidenceAfterMilliseconds` | 数值，默认 `0` | 非负 ms，只扩展证据上下文，不改变检查期限 |
| `Parameters` | 数组，默认 `[]` | 命名参数定义 |
| `Rules` | 数组，默认 `[]` | 执行时至少一条启用规则 |

`Dbc` 对象：`FileName` 为 DBC 文件名；`Sha256` 为原文件字节的 64 位十六进制 SHA-256；可选 `RelativePath` 相对用例目录，不能是绝对路径。不能对文件名、解析后的内容或重新换行后的文本计算哈希代替原文件哈希。修改 DBC 后必须重新确认绑定。

规则字段：

| 字段 | 默认 / 用途 |
| --- | --- |
| `Id`、`Name`、`Description`、`Enabled` | Id 必填、非空且规则间唯一；名称非空；说明默认空；Enabled 默认 true |
| `Trigger`、`Target` | 必须有可绑定的信号条件，结构见第 3 节 |
| `TriggerMode` | 仅 `ConditionEntry` |
| `InitialCondition` | 默认 `RequireExitThenEntry`；另可选 `TriggerIfAlreadyTrue` |
| `HoldMilliseconds` | 操作数，默认 `{ "Number": 0 }`，即主触发消除抖动时间 |
| `Preconditions` | 条件数组，默认 `[]`，全部 AND |
| `AssertionMode` | 默认 `ImmediateState`，其他模式见第 5 节 |
| `ContinuousMilliseconds` | 仅 ContinuousHold 使用的正数时长操作数 |
| `ResponseMilliseconds` | 仅 TimedResponse 使用的非负时长操作数 |
| `ResponseSatisfaction`、`RetriggerPolicy` | 仅 TimedResponse 使用的字符串代码 |

不适用的可空模式字段省略或为 `null`，不要保留从另一模式复制的配置。文件没有日志输入路径、通道筛选、方向筛选或运行输出目录字段；这些不是用例规则的一部分。

## 3. 信号、比较与数据有效期

### 3.1 信号引用

完整结构为 `{ "MessageId": 257, "Format": "Standard", "RequiredProtocol": null, "MessageName": "Status", "SignalName": "Voltage", "Unit": "V" }`。

- `MessageId` 是十进制 JSON 整数；十六进制 `0x101` 对应 `257`，JSON 中不能写 `0x101`。
- `Format` 只允许 `Standard` / `Extended`；标准 ID 最大 2047，扩展 ID 最大 536870911。
- `RequiredProtocol` 取 `null` / `ClassicCan` / `CanFd`，须等于 DBC 解析后的协议要求。未指定协议的兼容绑定为 `null`，不能凭日志帧类型自行改成 ClassicCan。
- 报文名、信号名、单位、枚举名称和原始编码均须与实际 DBC 完全一致。不能只按同名信号绑定；不使用 VECTOR__INDEPENDENT_SIG_MSG 中的信号。

### 3.2 条件与操作数

条件字段为 `Signal`、`Comparison`、`Value`、可选 `UpperValue`、`Tolerance`、`DataValidity`。

操作数恰好一种有效形式，未用的属性省略或置 null，不能同时填写：

- 固定数值：`{ "Number": 60 }`。必须有限，数值信号填物理值 `raw × factor + offset`，不是原始位值。
- 参数引用：`{ "Parameter": "MinimumVoltage" }`。名称区分大小写；禁止公式和参数之间的递归引用。
- 枚举：`{ "Enumeration": { "RawValue": 1, "Name": "On" } }`。按 DBC 原始编码及名称精确匹配，不做物理缩放；不得凭猜测创造枚举项。

| Comparison 代码 | 物理值 x 的判定 | Value / UpperValue / Tolerance |
| --- | --- | --- |
| `Equal` | abs(x − 期望值) ≤ 容差 | Value；Tolerance 默认数值 0、必须非负 |
| `NotEqual` | abs(x − 期望值) > 容差 | 同上 |
| `Greater` / `GreaterOrEqual` | x > / ≥ 期望值 | 只使用 Value，不加容差 |
| `Less` / `LessOrEqual` | x < / ≤ 期望值 | 只使用 Value，不加容差 |
| `Inside` | 下限 ≤ x ≤ 上限 | Value 为下限，UpperValue 为上限，不加容差 |
| `Outside` | x < 下限 或 x > 上限 | 同上；端点不属于 Outside |

上下限相等合法，下限大于上限拒绝。枚举只支持 Equal / NotEqual，比较原始枚举编码，不使用容差或区间。

### 3.3 有效期（不是响应期限）

- `{ "Mode": "Automatic" }`：默认方式，采用一个有效 DBC 报文周期；无有效周期时 100 ms。
- `{ "Mode": "Manual", "ManualMilliseconds": 100 }`：非负 ms，最大不超过 TimeSpan 可表示范围。
- 数据龄期 =（判读时间 − 采样时间）× 1000 ms。龄期等于有效期仍有效，超过才过期。
- 手动 0 ms：只在龄期 0 时有效，正龄期立即过期；不是无限有效，也不是恢复自动值。
- 每个条件独立计算。缺失、过期、解码失败为未知，不默认真或假。只能沿用先前有效值，不插值、不借未来帧。
- 例：factor=2、offset=3、raw=5 时，数值期望填 13。B 在 1 s 更新、有效期 100 ms，则 1.1 s 可用，1.1001 s 过期。

## 4. 触发、消抖与前置条件

1. 主触发检查“条件进入”：有效不满足 → 有效满足产生 t0；不是每条满足采样都触发。持续满足不重复触发，未知或过期不构成有效退出。
2. `RequireExitThenEntry`（默认）：首次有效 A 已满足时不触发，先看到有效不满足再进入。`TriggerIfAlreadyTrue`：首次有效 A 满足即作为 t0。仍要检查消抖及前置条件。
3. `HoldMilliseconds` 默认 0 ms，不隐含 A 要持续成立。显式填 20 ms 才要求 A 有效且持续成立至 t0＋20 ms，确认时刻不改变 t0。刚好消抖到期时 A 退出，可确认已保持满；此前退出为短脉冲。
4. 非零消抖期间，B 从原始 t0 开始检查；已出现的合格响应、坏值或证据缺口先保留。A 确认后提交目标结论；A 提前退出或未能确认只产生候选审计，不伪造 B 违例。
5. `Preconditions` 在 t0 冻结，全部 AND。全部有效满足才准入；任一有效不满足为 NotApplicable（即使另有未知项）；没有明确不满足但存在未知为 Indeterminate。后续改变不重新检查前置条件。
6. 即时、限时响应、定时连续保持在确认后不再要求 A 持续成立。只有 ContinuousConstraint 显式要求 A 成立期间检查 B。
7. 同一原始帧整体解码后再判定。相同时间戳的不同帧保持源顺序，后面的帧不能给前面的即时判定提供证据。离线不按通道/方向筛选，但保留这些元数据作为证据。

## 5. 四种判定方式及再次触发

| AssertionMode | 必填模式字段 | 检查内容 |
| --- | --- | --- |
| `ImmediateState` | 无额外字段 | 在 t0 检查最近有效 B（含本帧），满足通过、有效不满足违例、未知无法判定；不等待恢复 |
| `TimedResponse` | ResponseMilliseconds、ResponseSatisfaction、RetriggerPolicy | 在闭区间 [t0, t0＋期限] 等待合格的新目标响应；期限可为 0 |
| `ContinuousHold` | ContinuousMilliseconds > 0 | 闭区间 [t0, t0＋时长] 全程检查 B，包括起止点；一次坏值即结束本次并记违例 |
| `ContinuousConstraint` | 无额外字段 | A 有效且成立期间 B 必须一直有效满足；A 明确退出后正常结束 |

### 5.1 限时响应

- `ReceiveExpectedValue`：窗口内收到一条满足条件的真实采样即可，不要求先不满足。触发前的缓存满足值本身不算响应。
- `EnterExpectedValue`：要求有效的不满足 → 满足转换。触发前仍有效的不满足采样可作为基线；缺失/过期基线、重复满足值不能证明转换。
- 截止时间戳的全部帧检查完后才判超时；完整观察至截止无合格响应为违例。证据缺口、输入异常或 EOF 过早等不能伪造确定超时，依实际原因无法判定。
- `Independent`（推荐）：每次合法触发独立检查；一个响应可以满足多个尚在等待的窗口。
- `IgnoreOverlap`：仍有旧等待时，新触发只记忽略审计，旧截止不变。
- `Restart`：用新 t0 开窗，旧等待标 Replaced；已终局的旧结果不改变。
- **非零消抖只能用 Independent**；其余两个组合执行前拒绝。新触发的前置条件不适用/未知时，不替换旧等待。

### 5.2 连续检查

- 连续保持的结束点包含在检查内，坏值刚好出现在结束点也违例；同一结束时间戳所有帧都处理后才通过。
- 连续检查中，采样间仅在有效期内保持前值；缺口是无法判定，不以插值补齐。后续恢复不能撤销已经形成的终局。
- 持续约束：同一帧 A 退出、B 变坏，按 A 已退出正常结束；B 在更早帧已经坏则保留违例。
- 正常 EOF：限时响应/连续保持未到截止则无法判定；持续约束可给出有限“观测范围通过”，不证明未来。用户取消时未决实例记 Canceled，已终局结果保留。

## 6. 命名参数与运行覆盖

参数对象包含 `Name`、`Type`、`DefaultValue`、`Unit`、可选 `Minimum` / `Maximum` / `EnumSignal`、`Description`。

| Type | 单位与绑定 | 默认值及范围 |
| --- | --- | --- |
| `Number` | 单位必须等于引用信号单位，包括大小写及空字符串 | Number 固定值；可选有限上下限，含端点 |
| `Duration` | Unit 必须是 `ms` | 非负 Number；引用字段再检查是否必须正数及精度 |
| `DbcEnum` | EnumSignal 是完整信号引用，Unit 必须空 | Enumeration 固定项；不填 Minimum / Maximum |

名称唯一且区分大小写；DefaultValue 不能引用另一个参数。数值参数只能用于相同单位的数值字段，时长参数只能用于时长字段，枚举参数只能用于同一绑定信号。

运行配置的勾选覆盖只影响本次；未勾选使用默认值。默认值与覆盖值必须分别合法，覆盖不能掩盖非法默认值；运行保存最终值和来源，不改变用例默认值与用例快照哈希。

## 7. 结果、证据与当前限制

- `Pass`：有足够证据满足要求；`Violation`：有效证据明确违反要求；`Indeterminate`：缺失/过期/异常等使结论不确定；`NotApplicable`：前置条件明确不适用。
- `Canceled`：用户停止时尚未终局；`Replaced`：重新计时替换旧等待。NotTriggered 是规则状态，表示没有形成有效触发，不能等同通过。
- 候选审计独立于目标断言：ShortPulse、HoldIndeterminate、HoldCanceled、OverlapIgnored 不应伪装成 B 的通过或违例。
- 核对 t0、消抖确认、截止、观测、采样及数据龄期，不能混为一个“发生时间”。保留文件名、原始行、运行 ID、规则 ID 及参数来源。
- 原用例文件 SHA-256 与执行快照哈希分别记录；BOM、排版、换行不同可能导致它们不同。
- 默认用例目录为程序目录 `ProtocolTests\Cases`；已有文件继续保存原路径。运行结果目录与用例目录不同。
- 当前限制：512 条启用规则、4096 个启用条件（含主触发/目标/前置）、1024 个唯一信号、1024 个待处理实例/候选。超限明确失败，不静默裁剪。
- 在线测试固定一个已经启动通道，仅该通道 Rx 参与判定；离线仍不筛通道/方向。在线无报文等待默认 5 秒，PC 单调计时仅用于健康监测，不推进设备业务期限。测试不创建或停止发送任务。
- 测试结束后可用“曲线与报文证据”从保存的原始日志核验并展开曲线、帧和真实行号，不依赖实时显示缓存、不重跑规则。在线前后文默认各 5 秒，可配置；资料不足明确显示实际范围。人工记录只复核运行冻结的字节前缀。
- 重开 JSON 结果仍需要对应原始资料；缺失时定位记录目录/DBC/模板，并核验哈希。新运行保存 DBC 和 CSV 模板快照，旧结果可定位对应版本，不能以同名文件代替。
- 一次交互复核最多 10 万原始帧、100 万相关采样；超限明确拒绝，不抽稀或静默截断核心证据。原始帧包含其他通道和发送活动；只有在线选定通道 Rx 参与解码，独立时钟不能对齐的活动按原始序号保留并显示未知时间。
- 从已保存或重开的结果按需勾选 Excel/PDF，未选不生成。报告语言可独立选中文/英文，不切换界面，也不翻译用户文字和 DBC 原文。通过实例默认只保留摘要及定位，勾选后才展开；违例/无法判定默认展开。
- 每次导出新建目录，重名追加序号，取消或失败不覆盖旧结果/报告。运行起止、保存、导出时间分开记录；旧结果没有的字段标为未记录，不猜测。报告只引用原始资料，不打包日志。
- Excel 含独立汇总、规则/条件、参数、实例、统计、证据索引及展开数据；行数超限自动续表，超过 15 位精度的数值以精确文本保留。PDF 的过长证据可分别展示触发/判定/截止附近各 250 ms 重点窗口，明确标注且不跨片段连线，完整范围和原始引用保留；PDF 上限 10000 页，超限拒绝而非裁掉内容。
- 当前不支持每条满足采样触发、任意表达式/脚本、主动 CAN 激励及非零消抖＋IgnoreOverlap/Restart。不生成一键原始资料包。

## 8. 完整可校验示例

这是合成教学协议，不代表客户协议：Request 从 0 变 1 后 100 ms 内，接收 Voltage ≥ 60 V。无前置、无消抖、使用独立窗口。

### 8.1 `example.dbc`

以下代码块按 UTF-8 **无 BOM、LF 换行并保留末尾换行**保存。该精确字节序列的 SHA-256 为 JSON 中的值；实际文件有任何字节变化都须重新计算并确认绑定。

```dbc
BO_ 256 Control: 8 ECU
 SG_ Request : 0|8@1+ (1,0) [0|1] "" ECU
BO_ 257 Status: 8 ECU
 SG_ Voltage : 0|16@1+ (0.1,0) [0|6553.5] "V" ECU
```

### 8.2 `example.cantest.json`

```json
{
  "FormatVersion": 1,
  "Id": "ce455c6b-9195-41f5-8782-c12f13bcf503",
  "Name": "Request voltage response",
  "Description": "Synthetic authoring example, not a customer requirement",
  "UserVersion": "1.0",
  "Dbc": {
    "FileName": "example.dbc",
    "Sha256": "e8cf2dce15ac078e35dea384978705737ebc9949cb5d52412e2e7ec47631a2c9",
    "RelativePath": "example.dbc"
  },
  "EvidenceBeforeMilliseconds": 10,
  "EvidenceAfterMilliseconds": 10,
  "Parameters": [
    {
      "Name": "MinimumVoltage",
      "Type": "Number",
      "DefaultValue": { "Number": 60 },
      "Unit": "V",
      "Minimum": 0,
      "Maximum": 100,
      "Description": "Required physical voltage"
    },
    {
      "Name": "ResponseMs",
      "Type": "Duration",
      "DefaultValue": { "Number": 100 },
      "Unit": "ms",
      "Minimum": 0,
      "Maximum": 500,
      "Description": "Response deadline from original t0"
    }
  ],
  "Rules": [
    {
      "Id": "5b41bb0f-cd4a-44d5-8bae-cf79bd5bbc89",
      "Name": "Request to voltage within 100 ms",
      "Description": "Receive a new matching sample, including the endpoint",
      "Enabled": true,
      "Trigger": {
        "Signal": { "MessageId": 256, "Format": "Standard", "RequiredProtocol": null, "MessageName": "Control", "SignalName": "Request", "Unit": "" },
        "Comparison": "Equal",
        "Value": { "Number": 1 },
        "Tolerance": { "Number": 0 },
        "DataValidity": { "Mode": "Automatic" }
      },
      "TriggerMode": "ConditionEntry",
      "InitialCondition": "RequireExitThenEntry",
      "HoldMilliseconds": { "Number": 0 },
      "Preconditions": [],
      "Target": {
        "Signal": { "MessageId": 257, "Format": "Standard", "RequiredProtocol": null, "MessageName": "Status", "SignalName": "Voltage", "Unit": "V" },
        "Comparison": "GreaterOrEqual",
        "Value": { "Parameter": "MinimumVoltage" },
        "Tolerance": { "Number": 0 },
        "DataValidity": { "Mode": "Automatic" }
      },
      "AssertionMode": "TimedResponse",
      "ResponseMilliseconds": { "Parameter": "ResponseMs" },
      "ResponseSatisfaction": "ReceiveExpectedValue",
      "RetriggerPolicy": "Independent"
    }
  ]
}
```

### 8.3 `example.asc` 与人工预期

```asc
date Wed Oct 28 10:00:00.000 2026
base hex timestamps absolute
internal events logged
0.000000 1 100 Rx d 8 00 00 00 00 00 00 00 00
0.000000 1 101 Rx d 8 57 02 00 00 00 00 00 00
0.010000 1 100 Rx d 8 01 00 00 00 00 00 00 00
0.090000 1 101 Rx d 8 57 02 00 00 00 00 00 00
0.110000 1 101 Rx d 8 58 02 00 00 00 00 00 00
```

预期：1 个触发、1 个通过、0 个违例；t0＝0.01 s，截止＝0.11 s，实际响应＝100 ms，物理值＝60 V（小端 raw＝600）；主触发行 6，目标行 8。DBC 无周期，所以自动有效期为 100 ms。将最后一帧改为 0.110001 s，应得到超时违例，而不是通过。

## 9. 独立边界验证与交付清单

- 每条规则各自构造通过、有效坏值、缺失/过期、未触发；先写预期，再执行，不按软件输出倒改预期。
- 对每个阈值测试等于、刚小于、刚大于；对区间测试两个端点、内部、外部、上下限相等及倒置拒绝。
- 对每个时间字段测试零值许可、精确端点、刚超端点；手动 0 ms 测试同帧、同时间后续帧及正龄期。
- 消抖测试短脉冲、恰好保持满、确认前已响应/已坏/已缺口、两次独立触发；明确确认时刻与 t0 不同。
- 连续检查测试开始点坏值、期间坏值、结束点坏值、结束点同时间后续坏帧、过早 EOF、取消及恢复后不改判。
- 持续约束测试同帧 A 退出/B 变坏及前帧 B 先坏，限时响应分别测试两种满足方式与三种合法再次触发策略。
- 交付：用例、DBC 身份、需求映射、参数说明、假设/未支持项、合成日志、人工预期、实际结果目录与差异说明。示例通过不表示整套客户协议验收通过。
