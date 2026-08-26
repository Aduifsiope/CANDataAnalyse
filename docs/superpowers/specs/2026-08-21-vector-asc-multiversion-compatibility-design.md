# Vector ASC 多版本兼容设计

## 1. 背景与目标

项目已引入 `assets/asc-samples/Vector_ASC_Sample_Library`，其中包含 pre-7.0、7.0、7.1、7.2、7.5、8.0、8.1、8.2、8.5、9.0、10.0、10.0.1 和 12.0 等代表样例。

当前解析器只能完整处理短格式、`base hex`、绝对时间的 Classic CAN 数据帧。多版本探针确认存在以下缺口：

1. `base dec` 仍按十六进制解释 CAN ID 和 Data。
2. 数据帧不接受 `Length`、`BitCount`、`ID =` 等可选尾部字段。
3. RTR 不支持省略 DLC、携带 DLC或携带尾部字段的常见变体。
4. `timestamps relative` 没有按事件时间增量累计。
5. 本地化星期名称可能使 ASC `date` 头解析失败。
6. `TriggerEvent`、`Statistic`、总线状态和部分协议事件可能被误计为错误行。

本次兼容扩展目标：

- 正确解析样本库中各版本的 Classic CAN 数据帧。
- 正确统计 Classic RTR、Classic Error Frame、非法 Classic 帧和普通忽略行。
- 保持 CAN FD 首版边界：识别后明确跳过，不误解析成 Classic CAN。
- 绝对时间、相对时间、十六进制和十进制语义正确。
- 正式解析和实时增量解析继续复用同一个单行解析模块。

## 2. 支持边界

### 2.1 本次支持

- Header：无版本头、`// version`、`base hex/dec`、`timestamps absolute/relative`。
- Classic CAN：标准帧、带 `x` 的扩展帧、Rx/Tx、0-8 字节数据帧。
- RTR：无 DLC、带 DLC，以及带可选尾部元数据的形式。
- Classic Error Frame：短格式和带错误详情的格式。
- 可选尾部：`Length =`、`BitCount =`、`ID =`。
- Internal events：TriggerBlock、Start of measurement、Statistic、Status、TriggerEvent 和已知协议事件。
- ASC `date`：12/24 小时制、可选小数秒，以及可忽略的本地化星期名称。

### 2.2 本次不支持

- CAN FD 数据帧、FD RTR 和 FD Error Frame 的数据输出。
- J1939TP 等重组后的高层协议消息输出。
- 仅根据 `// version` 选择固定列结构。

CAN FD 和高层协议行必须被识别为不支持内容并跳过，不能污染 Classic CAN 数据流，也不能因为字段形态不同被误计为普通 Classic 格式错误。

## 3. 模块设计

### 3.1 外部接口保持不变

继续使用：

```csharp
Task<LogParseSummary> ParseAsync(
    LogParseRequest request,
    Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
    IProgress<LogParseProgress>? progress = null,
    CancellationToken cancellationToken = default)
```

调用方不需要知道 ASC 版本、数制或时间模式。多版本复杂度全部保留在解析模块内部。

### 3.2 单一解析入口

`AscLogFrameParser` 只负责流式读取、进度、取消和调用消费者。所有单行语义统一放入 `AscIncrementalLogLineParser`，删除或停止维护重复的 Classic CAN 单行解析实现，防止正式解析与实时跟随产生差异。

### 3.3 解析上下文

在增量解析器内部维护 `AscParseContext`：

- `NumberBase`：Hex / Decimal，默认 Hex。
- `TimestampMode`：Absolute / Relative，默认 Absolute。
- `AccumulatedRelativeSeconds`：相对时间事件累计值。
- `TimestampResolver`：ASC 头日期或文件时间推导出的绝对时间基准。

上下文只由头部行改变，不暴露给 UI 和其他调用方。

## 4. 行处理顺序

每行按以下顺序识别，避免内部事件被当作损坏的 Classic 帧：

1. 空白、注释、版本和 TriggerBlock 边界。
2. `date` 头。
3. `base <hex|dec> timestamps <absolute|relative>` 头。
4. 提取可选的行首时间；相对时间模式下，所有带时间的事件都推进累计时钟。
5. CAN FD、J1939TP 等明确不支持的帧或协议事件。
6. Classic Error Frame。
7. Start of measurement、Statistic、Status、TriggerEvent 等内部事件。
8. Classic 数据帧或 RTR 候选。
9. 无法识别但明显具有 Classic 帧前缀的行计入错误行；其他文本计入忽略行。

相对时间必须对所有带时间事件累计，而不只是最终输出的数据帧。否则夹在数据帧之间的 RTR、错误帧或内部事件会造成后续数据帧绝对时间偏差。

## 5. Classic CAN 解析规则

### 5.1 固定前缀

固定字段为：

```text
Timestamp Channel CAN-ID Direction Kind
```

- Channel 必须是大于等于 1 的十进制整数。
- Direction 仅接受 Rx / Tx，不区分大小写。
- CAN ID 和 Data 使用当前 `base` 数制。
- `x` 后缀明确表示扩展帧；没有 `x` 时，ID 大于 `0x7FF` 继续按扩展帧推断并计入推断统计。

### 5.2 数据帧

`Kind = d` 后必须存在 DLC。DLC 必须表示 0-8；随后严格读取 DLC 个 Data 字节。

读取完 Data 后允许出现已知尾部元数据：

```text
Length = <number>
BitCount = <number>
ID = <number>[x]
```

尾部 `ID =` 仅为日志元数据，不替换前缀中的 CAN ID。未识别的多余尾部仍判为错误，避免宽容解析吞掉损坏数据。

### 5.3 RTR

`Kind = r` 后支持：

- 直接结束，表示未提供 DLC。
- 一个 0-8 的 DLC 后结束。
- 以上两种形式后继续出现已知尾部元数据。

RTR 不读取 Data 字节。DLC 非法或尾部结构损坏时计入错误行。

### 5.4 数制

- `base hex`：CAN ID、DLC 和 Data 按十六进制读取。
- `base dec`：CAN ID、DLC 和 Data 按十进制读取。
- Timestamp 始终使用带小数点的十进制浮点数。
- Channel 始终使用十进制整数。
- 尾部字段只做结构验证，不依赖其数值生成 `CanFrame`。

## 6. 时间处理

### 6.1 Absolute

帧时间为 ASC 头起始日期时间加当前行时间。

### 6.2 Relative

每个带时间事件的时间值表示相对上一事件的增量：

```text
AccumulatedRelativeSeconds += currentLineDelta
```

输出帧时间为 ASC 头起始日期时间加累计值。负数和非有限增量按错误事件处理，不允许产生倒退时间。

### 6.3 日期头

日期解析先移除不参与时间计算的星期 token，再使用不区分大小写的月份、12/24 小时制和可选 1-7 位小数秒解析剩余内容。星期名称无法识别不能阻断月份、日期和时间解析。

若日期头仍无法解析，保留当前文件时间回退策略，但必须确保帧数据仍可读取。

### 6.4 无日期头的回退基准

缺少有效 `date` 头时，文件最后修改时间视为最后一个有效数据帧的绝对时间。用于反推起点的末帧相对时间必须通过与正式解析相同的 ASC 上下文计算：

- 读取 `base hex/dec`，不能使用默认十六进制猜测尾行。
- 读取 `timestamps absolute/relative`。
- Relative 模式累计数据帧、RTR、Error Frame、CAN FD 和内部事件等所有带时间记录。
- 只记录最后一个有效 Classic 数据帧对应的累计时间，尾随非数据事件不改变“最后数据帧对齐文件修改时间”的语义。

禁止只读取文件尾行的原始时间 token。有效 `date` 头应在正式解析前快速识别并锁定，此时不执行额外的全文件回退扫描；只有确实缺少有效日期头时才进行无帧载荷分配的前向上下文扫描。

### 6.5 Absolute 当天秒数兼容模式

Vector 标准的 `timestamps absolute` 表示相对测量开始的偏移，默认仍按 `date` 完整时刻加行时间计算。部分第三方导出文件虽声明 `absolute`，行时间实际是当天从零点开始累计的秒数，例如 `66707.150900` 表示 `18:31:47.150900`。若继续叠加头部时刻，会重复增加时分秒并跨到错误日期。

仅同时满足以下条件时启用当天秒数兼容模式：

- 有可解析的 `date` 头，且声明 `timestamps absolute`。
- 头部缺少标准 `internal events logged`、TriggerBlock 和 `Start of measurement` 标记。
- 首个带时间记录位于一天范围内，数值不小于 6 小时，并与头部时刻的环形距离不超过 6 小时。

兼容模式使用 `date` 的日期零点作为基准；标准 ASC 仍使用完整头部时刻。模式在头部预检阶段确定并锁定，正式解析再次读取 `date` 行时不得覆盖。

## 7. 样本验收矩阵

| 节点 | Classic 验收结果 |
|---|---|
| pre-7.0 | 2 数据帧、1 RTR、1 Error Frame |
| 7.0 | 2 数据帧 |
| 7.1 | 2 数据帧，第二帧时间为相对增量累计结果 |
| 7.2 | 2 数据帧、1 RTR、1 Error Frame，ID/Data 按十进制转换 |
| 7.5 | 2 数据帧、1 Error Frame，尾部字段不影响数据 |
| 8.0 | 2 数据帧、1 RTR，接受数值 ID 尾部 |
| 8.1 | CAN FD 行全部识别并跳过 |
| 8.2 | 2 数据帧，毫秒日期头生效 |
| 8.5 | CAN FD 行跳过，1 Classic RTR |
| 9.0 | Classic 数据、RTR、Error Frame 正确分类；CAN FD 跳过 |
| 10.0 | 1 数据帧、1 Error Frame，TriggerEvent 忽略 |
| 10.0.1 | `issue_1256.asc` 的 1457 条 Classic 数据帧全部输出 |
| 12.0 | 3 条合法 Classic 数据帧输出；DLC `D` 的越界夹具计为错误 |

`single_frame.asc` 中没有 CAN FD 标识但携带 64 字节载荷，不符合 Classic CAN 0-8 字节范围，继续计为错误行；不得为了让样本“全绿”而输出错误的 Classic `CanFrame`。

## 8. 测试策略

### 8.1 最小单元测试

- Hex / Decimal 的标准 ID、扩展 ID和 Data。
- Absolute / Relative 时间，并验证内部事件也推进相对时钟。
- 数据帧无尾部、部分尾部和完整尾部。
- RTR 无 DLC、带 DLC、带尾部和非法 DLC。
- 12/24 小时日期、毫秒日期和本地化星期 token。
- 无日期头的 Relative 日志包含内部事件、CAN FD、RTR 和 Error Frame 时，末帧仍准确对齐文件修改时间。
- 无日期头的 Decimal 日志按声明数制完成末帧时间推导。
- Absolute 当天秒数变体不会重复叠加头部时刻，标准大偏移 ASC 仍保持测量起点语义。
- TriggerEvent、Statistic、Status、J1939TP、CAN FD 的分类。
- 非法 ID、DLC、Data、未知尾部仍准确计入错误行。

### 8.2 语料库集成测试

测试从仓库相对路径 `assets/asc-samples/Vector_ASC_Sample_Library` 读取文件，不使用开发机绝对路径。每个代表文件断言数据帧、RTR、Error Frame、错误行及关键首帧 ID/Data；CAN FD 文件断言不会输出 Classic 数据帧。

公开夹具和 synthetic 夹具保持原样，不在测试中改写。测试期望保存在测试代码或项目自有期望清单中，避免修改第三方语料。

### 8.3 公共行为回归

- `AscLogFrameParser` 与 `AscIncrementalLogLineParser` 对同一行序列产生一致结果。
- 实时跟随半行拼接后使用同一上下文继续解析。
- 进度、取消、消费者异常传播和大文件有界内存不回归。
- `assets/temp.asc` 现有性能结果不得明显退化。

## 9. 实施顺序

1. 以 7.5/8.0/10.0.1 样本建立尾部字段红测。
2. 实现 `AscParseContext` 和 header 数制/时间模式状态。
3. 重构 Classic 数据帧和 RTR 为“固定前缀 + 有效载荷 + 可选尾部”解析。
4. 修正内部事件、CAN FD 和高层协议行分类。
5. 扩展日期头解析并验证本地化星期场景。
6. 加入逐版本语料库集成测试和实时增量解析回归。
7. 运行全量测试、构建、`git diff --check` 和 ASC 性能样本。

## 10. 设计约束

- 不为每个 Vector 版本复制一套解析器。
- `// version` 只用于诊断，不作为唯一语法开关。
- 不因 CAN FD 未支持而误输出 Classic 数据。
- 不自动修复、排序或猜测损坏帧。
- 不改变 `CanFrame`、`ILogFrameParser` 和下游解码接口。
