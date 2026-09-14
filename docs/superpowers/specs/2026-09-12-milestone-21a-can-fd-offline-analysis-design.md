# M21A：CAN FD 离线分析编码设计

日期：2026-09-12  
代码基线：`c6c8c2f`（M20）  
状态：实现完成，待代码审查与人工验收

## 1. 目标与边界

M21A 在现有离线工作流中加入 CAN FD，不另建第二套导入、信号选择、曲线或导出流程。用户仍然导入 DBC 和 ASC、选择信号、生成曲线并测量或导出；每条 ASC 数据行自行确定是 Classic CAN 还是 CAN FD。

本里程碑包含：

- Vector 风格 `CANFD` ASC 数据行，支持纯 FD 和 Classic/FD 混合日志。
- CAN FD 标准/扩展 ID、通道、Rx/Tx、BRS、ESI、DLC 编码、实际数据长度和 0-64 字节负载。
- DBC 9-64 字节报文、0-511 bit 起始位置的信号，以及 `VFrameFormat` 协议声明。
- Classic/FD 协议匹配、兼容匹配和不匹配诊断。
- FD 信号沿用当前信号树、曲线、游标、保持/断线、Excel 和 PNG 逻辑。

本里程碑不包含：

- Classic/FD 文件级模式选择。
- 设备连接、在线收发、硬件 SDK 或 CAN FD 波特率配置。
- 完整 DBC Attribute 编辑器或所有厂商 ASC 方言。
- 在内存中长期保存大型日志的全部原始帧。

## 2. 当前代码结论

当前链路为：

```text
ASC/CSV -> ILogFrameParser -> CanFrame -> SelectedSignalFrameDecoder
        -> SignalTimeSeries -> ChartWorkspace / ExcelDataExporter
```

M21A 的主要阻断点位于前半段：

1. `CanFrame` 只允许最多 8 字节，没有协议、通道、方向、DLC 编码、BRS 和 ESI。
2. `AscIncrementalLogLineParser` 使用 32 个 token 的固定缓冲区，并明确忽略所有 `CANFD` 行。
3. `CanMessageDefinition` 没有 DBC 协议约束；`CustomDbcParser` 不读取 `VFrameFormat`。
4. `SelectedSignalFrameDecoder` 只按 `(ID, 标准/扩展)` 匹配，无法区分未知 ID、协议不匹配和兼容匹配。
5. `ClassicCanSignalDecoder` 的位提取算法实际上可访问任意负载字节，但名称和测试仍限定为 Classic CAN。

曲线和导出层消费的是解码后的 `SignalTimeSeries`，不应新增 CAN FD 专用分支。只要统一帧和解码结果正确，这些功能应通过回归测试证明复用，而不是复制实现。

## 3. 总体设计

```text
                         +-----------------------+
ASC header / timestamp ->| AscIncrementalParser  |
                         +-----------+-----------+
                                     |
                  +------------------+------------------+
                  |                                     |
        +---------v----------+                +---------v---------+
        | Classic line parser |                | CAN FD line parser|
        +---------+----------+                +---------+---------+
                  |                                     |
                  +------------------+------------------+
                                     v
                              unified CanFrame
                                     |
                                     v
DBC -> protocol rule resolver -> CanFrameMessageMatcher
                                     |
                                     v
                            selected signal decoder
                                     |
                                     v
                         existing chart / Excel / PNG
```

设计原则：

- 协议是每个 `CanFrame` 的属性，不是文件或工作区的全局状态。
- DLC 编码和实际数据长度是两个字段，不再混用一个 `Dlc` 表达两种含义。
- ASC 语法识别、DBC 协议解释和帧/报文匹配分别由独立模块负责。
- 解析错误只影响当前行；协议不匹配属于有效帧的解码诊断，不属于 ASC 语法错误。
- 大文件继续流式处理，只累积用户已选信号的时序数据。

## 4. 统一帧模型

### 4.1 新类型

```csharp
public enum CanProtocolType
{
    ClassicCan,
    CanFd
}

public enum CanFrameDirection
{
    Unknown,
    Receive,
    Transmit
}
```

`CanFrame` 增加：

```csharp
public CanProtocolType Protocol { get; }
public int? Channel { get; }
public CanFrameDirection Direction { get; }
public int DlcCode { get; }
public int DataLength => Data.Count;
public bool BitRateSwitch { get; }
public bool ErrorStateIndicator { get; }
```

保留现有 `CreateDataFrame(...)`，它继续作为 Classic CAN 兼容入口，避免 CSV 和已有测试被无关改写。新增两个语义明确的工厂：

```csharp
CreateClassicDataFrame(..., int? channel, CanFrameDirection direction)
CreateCanFdDataFrame(..., int dlcCode, IReadOnlyList<byte> data,
                     int? channel, CanFrameDirection direction,
                     bool bitRateSwitch, bool errorStateIndicator)
```

`CanFrame` 工厂统一验证 ID 范围、标准/扩展格式、协议负载上限及 DLC/长度关系，并复制一次负载。现有 `Dlc` 属性在 M21A 暂时保留为 `DataLength` 的兼容别名，新增代码禁止用它表示 FD 的四位 DLC 编码。

### 4.2 DLC 规则模块

新增内部模块 `CanDataLengthCode`，作为唯一换算入口：

| DLC code | 实际字节数 |
| ---: | ---: |
| 0-8 | 0-8 |
| 9 | 12 |
| 10 | 16 |
| 11 | 20 |
| 12 | 24 |
| 13 | 32 |
| 14 | 48 |
| 15 | 64 |

FD ASC 中只含数字的 DLC token 按十进制解释，`A-F/a-f` 按十六进制解释，因此用户样本中的 `15` 和 Vector 样本中的 `f` 都表示 code 15。实际长度字段始终按十进制解释。负载字节继续服从 ASC 的 `base hex/dec`。

## 5. ASC 解析设计

### 5.1 拆分职责

`AscIncrementalLogLineParser` 继续独占以下状态：

- `base hex/dec`。
- `timestamps absolute/relative`。
- 日期头和绝对时间解析。
- relative 事件时间累计。
- 汇总计数和单行错误隔离。

数据行解析拆为两个内部组件：

- `AscClassicDataLineParser`：承接现有 Classic 行规则。
- `AscCanFdDataLineParser`：只负责 CAN FD 行结构和字段验证。

二者输出内部 `ParsedAscFrame`，外层再统一生成 `CanFrame` 和更新时间汇总。这样 CAN FD、Classic 数据、RTR、ErrorFrame 和内部事件继续使用同一条时间线，`LogTimestampTailScanner` 也可复用完全相同的解析上下文。

### 5.2 CAN FD 行布局

首版明确支持样本库中已出现的两类布局：

```text
<time> CANFD <channel> <Rx|Tx> <id> [symbolic-name] <BRS> <ESI> <DLC> <length> <data...> [timing-tail]

<time> CANFD <channel> <id> <Rx|Tx> <BRS> <ESI> [d] <DLC> <length> <data...> [timing-tail]
```

识别步骤：

1. 第二个 token 必须为 `CANFD`。
2. 通过 `Rx/Tx` 所在位置判定布局，不通过固定 ID 下标猜测。
3. ID 后允许一个可选符号名；符号名不参与匹配。
4. BRS、ESI 只接受 `0/1`。
5. 可接受部分导出器写出的可选 `d` 标记。
6. DLC code 必须为 0-15；实际长度必须属于合法长度集合且等于 DLC 映射值。
7. 精确读取 `length` 个负载字节；剩余 token 只在符合已知 Vector timing tail 结构时接受。
8. 字段缺失、负载不足、额外负载无法解释或 DLC/长度冲突时，该行计为 `ErrorLine`，不得截断。

CAN FD `ErrorFrame` 继续计入 `ErrorFrames`；零长度数据行保留为零负载 FD 帧。M21A 不把任意未知 CANFD 文本误判成 Classic 数据。

### 5.3 Tokenizer 与性能

不能继续使用当前 32-token 上限。新增基于 `ReadOnlySpan<char>` 的 `AscTokenReader`，按需前进并返回 token span，不执行整行 `Split()`，也不为 payload 建立中间字符串数组。

正常数据帧最多只产生一次最终 `byte[]` 分配。`emitFrames: false` 的尾部时间扫描不分配 payload，但仍完整验证行并更新最后有效数据帧时间。

### 5.4 汇总

`LogParseSummary` 增加尾部可选字段，保留旧构造调用兼容：

```csharp
long ClassicDataFrames
long CanFdDataFrames
long CanFdBitRateSwitchFrames
long CanFdErrorStateIndicatorFrames
```

约束：`DataFrames == ClassicDataFrames + CanFdDataFrames`。CSV 当前仍产生 Classic CAN 帧；M21A 不扩展 CSV 模板为 CAN FD。

## 6. DBC 协议规则

### 6.1 报文协议规则

`CanMessageDefinition` 新增一个值对象：

```csharp
public CanMessageProtocolRule ProtocolRule { get; }

public sealed record CanMessageProtocolRule(
    CanProtocolType? RequiredProtocol,
    CanMessageProtocolRuleSource Source);
```

`RequiredProtocol == null` 表示兼容 Classic CAN 和 CAN FD。来源枚举用于诊断：

- `VFrameFormatAssignment`
- `VFrameFormatDefault`
- `PayloadLengthInference`
- `UnspecifiedCompatibility`

### 6.2 `VFrameFormat` 解析

新增内部 `DbcMessageProtocolResolver`，只读取以下三种语句：

```text
BA_DEF_ BO_ "VFrameFormat" ENUM ...;
BA_DEF_DEF_ "VFrameFormat" ...;
BA_ "VFrameFormat" BO_ <raw-message-id> <enum-index>;
```

不能硬编码 14/15。先从 `BA_DEF_` 取得 enum index 对应的标签，再识别：

- `StandardCAN` -> Classic + Standard
- `ExtendedCAN` -> Classic + Extended
- `StandardCAN_FD` -> FD + Standard
- `ExtendedCAN_FD` -> FD + Extended

每报文赋值优先于默认值。没有赋值时，若存在可识别的 `BA_DEF_DEF_`，按 DBC Attribute 默认语义应用；否则 DLC 大于 8 推断为 FD，DLC 不大于 8 设为兼容。

若标签为 `reserved`、索引越界、赋值指向不存在报文，或声明的标准/扩展格式与 `BO_` ID 表达冲突，产生带行号的明确诊断，不静默猜测。存在冲突的报文不进入可解码数据库，避免错误数据看似正常。

### 6.3 DBC 结构校验

- 报文长度允许 0-64；Classic 严格声明的报文不得超过 8。
- 信号长度仍为 1-64 bit，但起始位允许 0-511。
- Intel 和 Motorola 信号都必须验证其完整位范围位于报文长度内。
- 单个信号长度非法或超出报文负载时，跳过该信号并生成非阻断 `Warning`；同一 DBC 中的其他有效报文和信号仍可导入。
- `VECTOR__INDEPENDENT_SIG_MSG` 不按其 0 字节伪负载做位范围判断，但其中的信号仍必须满足 1-64 bit 长度约束。
- 现有扩展 ID flag、科学计数法、`VAL_`、缩放、偏移、有符号和枚举行为保持不变。

## 7. 协议匹配与解码

新增 `CanFrameMessageMatcher`，集中处理 `(ID, 标准/扩展格式, 协议规则)`，不把判断散落到 UI 或解码循环。

匹配结果为：

```csharp
UnknownMessage
StrictMatch
CompatibleMatch
ProtocolMismatch
```

匹配顺序：

1. 不存在同 ID、同标准/扩展格式的 DBC 报文：`UnknownMessage`。
2. DBC 有严格协议且与帧一致：`StrictMatch`。
3. DBC 协议兼容：Classic 或 FD 均为 `CompatibleMatch`。
4. DBC 有严格协议但与帧不一致：`ProtocolMismatch`，不解码信号。

`SelectedSignalFrameDecoder` 使用该模块，并新增：

```csharp
long ProtocolMismatchFrameCount
long CompatibleProtocolMatchCount
```

协议不匹配帧已经是有效 `CanFrame`，仍被传入统一帧消费者并保留原始协议和负载；这里只拒绝信号解码，不增加 `ErrorLines`，也不增加 `UnknownFrameCount`。为控制大型日志内存，应用不额外复制保存所有原始帧，原 ASC 文件仍是原始证据。

只有严格或兼容匹配成功的帧才加入 `ObservedMessages`。这样信号树的“未出现/弱化”不会因同 ID 但协议错误的帧被错误解除。

将 `ClassicCanSignalDecoder` 重命名为 `CanSignalDecoder`，复用其位提取实现并补齐 64 字节负载测试。解码器不判断协议，只按信号定义和实际 payload 做边界验证；协议判断只属于 matcher。

## 8. UI 与既有功能

### 8.1 诊断摘要

生成完成后的底部摘要调整为：

```text
Classic 12,345  CAN FD 6,789  错误行 3  协议不匹配 8  兼容匹配 120 ...
```

CAN FD 详情通过摘要的 tooltip 展示：

```text
CAN FD：6,789
BRS：6,100
ESI：12
```

这样 BRS/ESI 既保留在每帧模型中，也在当前没有原始帧列表的 UI 内可见。英文资源同步增加，不拼接 Core 层中文异常。

自动识别不弹确认框。只在文件不可读、没有任何有效数据帧或现有致命导入条件下阻止继续。

### 8.2 信号树、图表与导出

这些模块不新增协议专用状态：

- 信号树仍由 DBC 报文构建；64 字节报文和后段信号正常出现。
- `SelectedSignal` 的稳定键仍为报文 ID、标准/扩展格式和信号名。
- 兼容 DBC 报文可把同 ID/格式的 Classic 与 FD 帧解码到同一信号时序。
- 图表仍使用真实点、最多保持 2 秒后 NaN 断线、Marker 只切可见性等 M20 语义。
- Excel 原始采样和按秒汇总、PNG 导出均继续消费同一 `SignalTimeSeries`。

M21A 对这些层只补集成回归，禁止复制 FD 专用曲线或导出代码。

## 9. 预计代码改动

核心领域：

- `Domain/CanFrame.cs`
- 新增 `Domain/CanProtocolType.cs`
- 新增 `Domain/CanFrameDirection.cs`
- `Domain/CanMessageDefinition.cs`
- 新增 `Domain/CanMessageProtocolRule.cs`

ASC 与诊断：

- `LogParsing/AscIncrementalLogLineParser.cs`
- 新增 `LogParsing/AscTokenReader.cs`
- 新增 `LogParsing/AscClassicDataLineParser.cs`
- 新增 `LogParsing/AscCanFdDataLineParser.cs`
- 新增 `LogParsing/CanDataLengthCode.cs`
- `LogParsing/LogParseAccumulator.cs`
- `LogParsing/LogParseSummary.cs`
- `LogParsing/LogTimestampTailScanner.cs`

DBC 与解码：

- `Dbc/CustomDbcParser.cs`
- 新增 `Dbc/DbcMessageProtocolResolver.cs`
- `Dbc/ClassicCanSignalDecoder.cs` 重命名为 `CanSignalDecoder.cs`
- 新增 `SignalDecoding/CanFrameMessageMatcher.cs`
- `SignalDecoding/SelectedSignalFrameDecoder.cs`
- `SignalDecoding/SignalDecodingSummary.cs`

应用：

- `MainWindow.xaml.cs`
- `Resources/Localization/Strings.zh-CN.xaml`
- `Resources/Localization/Strings.en-US.xaml`

## 10. 实施顺序

按测试先行分为六组，每组单独保持可编译：

1. **统一帧与 DLC**：增加协议模型、工厂和完整 DLC 映射测试；CSV/Classic 回归必须保持绿。
2. **ASC CAN FD**：先覆盖两类布局、符号名、标准/扩展、BRS/ESI、0/8/12/64 字节及错误隔离，再接入外层时间和汇总。
3. **DBC 协议规则**：解析 enum、默认值和报文赋值，覆盖显式、推断、兼容及无效声明。
4. **协议匹配与 512-bit 定位**：实现 matcher，补严格/兼容/不匹配矩阵和 8 字节之后的 Intel/Motorola 解码。
5. **诊断 UI 和现有功能集成**：加入双语摘要；证明树、曲线、测量、Excel、PNG 无 FD 分支也可工作。
6. **语料与大型样本**：更新 Vector ASC 语料预期，执行强制本地样本全链路和内存/取消测试。

实施前新建 `codex/milestone-21a-can-fd-offline-analysis`。当前工作区已有他人留下的未提交需求和样本变更，建分支前先确认归属并备份，不能在 M21A 编码中顺带覆盖。

## 11. 测试设计

### 11.1 单元测试

- Classic 0-8 字节和 FD 0-64 字节工厂边界。
- DLC `0..15` 映射；`15/64`、`f/64` 成功；`9/8`、`15/48`、非法长度失败。
- 两类 CANFD token 布局、可选符号名、可选 `d`、Rx/Tx、标准/扩展、BRS/ESI。
- 混合日志中某条 FD 损坏时，前后 Classic/FD 有效帧均保留。
- relative 时间包含 Classic、FD、RTR、ErrorFrame 和内部事件后的累计结果。
- 无日期头尾扫与正式解析得到相同的最后有效 FD 数据帧时间。
- `VFrameFormat` enum 顺序变化、默认值、逐报文覆盖、DLC 推断和兼容规则。
- strict/compatible/mismatch/unknown 四种匹配结果及独立计数。
- Intel 信号跨第 8 字节边界、起始位 504；Motorola 信号位于后段；有符号、缩放和枚举不回归。

### 11.2 自动语料测试

把 `assets/asc-samples/Vector_ASC_Sample_Library` 中原先断言“CAN FD 跳过”的用例改为断言真实 FD 帧内容。至少覆盖：

- v8.1 CAN FD/BRS。
- v8.5 64 字节 FD 和 Classic RTR 混合。
- python-can 的符号名、扩展 ID、零长度和 ErrorFrame 样本。

提交一个小型、脱敏的 DBC+ASC fixture 供普通 CI 使用，包含显式 FD、推断 FD、兼容报文和协议冲突。

### 11.3 强制本地回归

大型私有样本保持 `.gitignore`，测试通过仓库相对目录查找并先验证 README 中的大小和 SHA-256。单独标记为 Explicit/local，不拖慢普通测试：

1. 完整解析 `CANFD_TEST_FILE.asc`，断言无截断、FD 数量正确、Classic 数量正确。
2. 加载 `CANFD_TEST_DBC.dbc`，断言 64 字节报文和最高位信号存在。
3. 选择至少一个跨第 8 字节边界及一个靠近 511 bit 的信号并完成解码。
4. 构建曲线源，验证真实点和 2 秒断线语义。
5. 导出 Excel 与 PNG，确认不崩溃且 Excel 含选中 FD 信号数据。
6. 记录耗时、峰值工作集和取消响应；不允许按日志帧数保存全部 `CanFrame`。

## 12. 验收门槛

- 纯 Classic、纯 FD、混合 ASC 均通过同一入口导入。
- 每条帧的协议、DLC code、实际长度、BRS、ESI、通道和方向准确。
- 任何 FD 行不得截断为 8 字节或伪装成 Classic。
- 协议不匹配不解码、不计语法错误，并在摘要中可见。
- DBC 64 字节和 0-511 bit 范围可解析，后段信号可正确解码。
- M20 的 Classic、曲线、测量、Excel 和 PNG 全量测试无回归。
- 普通测试、Release 构建、格式检查和大型样本本地回归全部通过后才提交实现。

建议最终命令：

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
dotnet build code/CANDataAnalyse.sln -c Release --no-restore
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore --filter "TestCategory=M21ALocal"
git diff --check
```

## 13. 参考依据

- 项目内 Vector ASC 多版本样本和 `COMPATIBILITY_MATRIX.md` 是首要兼容语料。
- python-can 的 ASC reader/writer 源码用于交叉核对 `CANFD`、符号名、DLC/DataLength、BRS 和 ESI 字段；其文档也说明 ASC 缺少公开正式规范，因此不能把单一第三方实现当成唯一语法。
- CAN FD DLC 映射按标准的 0-8、12、16、20、24、32、48、64 字节关系实现。
