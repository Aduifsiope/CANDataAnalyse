# 里程碑 5 信号解码模块设计

## 目标

将里程碑 4 输出的 `CanFrame` 流按 DBC 定义解码为用户已选信号的时间序列。
模块只处理 Core 领域逻辑，不提前实现信号选择 UI、曲线绘制或插值。

## 解码范围

- 只为 `SelectedSignal` 中的信号分配并写入时间和值数组。
- 报文使用 CAN ID 和标准帧/扩展帧格式联合匹配。
- 支持 Intel 和 Motorola Classic CAN 位布局、无符号和有符号值、factor 和 offset。
- DBC Min/Max 仅作参考，超范围物理值仍保留。
- Multiplexed Signal 不做专门选择器处理，沿用当前 DBC 普通信号定义。
- 解码结果必须是有限 `double`；`NaN` 或无穷值计为解码失败。

## 公共模型

- `SignalTimeSeries`：已选信号元数据、时间数组和值数组。
- `SignalDecodingSummary`：处理帧数、未知帧次数、不同未知 CAN ID、
  解码失败次数和未出现信号列表。
- `SignalDecodingResult`：所有已选信号时间序列及摘要。
- `SelectedSignalFrameDecoder`：构造时建立 DBC 和已选信号索引，
  `ProcessFrame` 逐帧处理，`BuildResult` 生成不可变快照。

未知 CAN ID 同时保留：

- `UnknownFrameCount`：未知报文帧出现总次数。
- `UnknownCanIds`：去重并排序后的未知 CAN ID 集合。

DBC 中存在报文但没有选中该报文的信号时，不算未知，也不执行任何信号解码。

## 未出现与失败

已选信号没有任何成功采样点时列入 `MissingSignals`，包括：

- 日志中没有对应报文。
- 已选信号在当前 DBC 中无法解析到定义。
- 报文出现，但 DLC 太短、定义不支持或解码结果无效。

报文出现但信号解码失败时，每次失败累计 `DecodeFailureCount`。失败不会终止其他信号
或后续帧的处理。

## 数据与性能

解码器直接作为日志解析器逐帧消费者使用，不保存原始 CAN 帧。只保留已选信号的真实采样点，
因此内存使用与最终曲线点数相关，而不是与日志中的全部帧或 DBC 全部信号相关。

`BuildResult` 复制内部数组，防止结果被后续处理修改。同一个解码器按单线程顺序消费帧，
不承诺并发调用安全。

## 验收

- Intel/Motorola、跨字节、有符号、factor/offset 解码正确。
- 只有已选信号生成时间和值数组，时间顺序与帧流一致。
- 标准帧和扩展帧不会因相同数值 ID 相互误匹配。
- 未知帧次数和不同未知 CAN ID 数量准确。
- 未出现信号和解码失败数量准确。
- 使用 `assets/temp.dbc` 和 `assets/temp.asc` 完成真实样本集成验证。

