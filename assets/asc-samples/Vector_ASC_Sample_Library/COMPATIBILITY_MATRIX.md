# 兼容性矩阵

符号：✓ 明确覆盖；— 不在该代表样例中；△ 公开夹具存在，但不能据此断言某个 Vector 版本的唯一语法。

| 节点 | 样例性质 | Version header | 关键格式特征 | Classic | Ext ID | RTR | Error | CAN FD | BRS | 时间/数制 | Internal/Trigger | 代表文件 |
|---|---|---:|---|---:|---:|---:|---:|---:|---:|---|---|---|
| pre-7.0 | synthetic | 无 | 短 Classic 行；无版本注释 | ✓ | ✓ | ✓ | ✓ | — | — | hex / absolute | ✓ | `synthetic/by_version/pre-7.0/pre_7_0_classic_trigger.asc` |
| 7.0 | synthetic | 7.0.0 | 首个版本注释节点 | ✓ | ✓ | — | — | — | — | hex / absolute | no internal | `synthetic/by_version/7.0/v7_0_version_header.asc` |
| 7.1 | synthetic | 7.1.0 | split `previous log file` | ✓ | — | — | — | — | — | hex / relative | no internal | `synthetic/by_version/7.1/v7_1_split_relative.asc` |
| 7.2 | synthetic | 7.2.0 | Classic 短格式末期 | ✓ | ✓ | ✓ | ✓ | — | — | **dec / relative** | no internal | `synthetic/by_version/7.2/v7_2_decimal_relative.asc` |
| 7.5 | synthetic | 7.5.0 | 增加 `Length`/`BitCount`；无数值 `ID =` | ✓ | ✓ | — | ✓ | — | — | hex / absolute | ✓ | `synthetic/by_version/7.5/v7_5_length_bitcount.asc` |
| 8.0 | synthetic | 8.0.0 | 增加尾部数值 `ID =` | ✓ | ✓ | ✓ | — | — | — | hex / absolute | ✓ | `synthetic/by_version/8.0/v8_0_numeric_id.asc` |
| 8.1 | synthetic | 8.1.0 | CAN FD 行、DLC/DataLength、CRC/timing 尾部 | — | ✓ | — | — | ✓ | ✓ | hex / absolute | ✓ | `synthetic/by_version/8.1/v8_1_canfd_brs.asc` |
| 8.2 | synthetic | 8.2.1 | header 日期毫秒（8.2 SP2 起默认） | ✓ | ✓ | — | — | — | — | hex / absolute | no internal | `synthetic/by_version/8.2/v8_2_millisecond_header.asc` |
| 8.5 | synthetic | 8.5.0 | ISO CAN FD、扩展 timing、64 字节、RTR DLC | ✓ | ✓ | ✓ | — | ✓ | ✓ | hex / absolute | ✓ | `synthetic/by_version/8.5/v8_5_iso_canfd_ext_timing_rtr.asc` |
| 9.0 | public fixture | 9.0.0 | 混合 Classic/FD、FD error、64 字节、split | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | hex / absolute | ✓ | `real/python-can/test_data/logfile.asc` 等 |
| 10.0 | synthetic | 10.0.0 | `TriggerEvent:`；旧 `log trigger event` 已 deprecated | ✓ | — | — | ✓ | — | — | hex / absolute | ✓ | `synthetic/by_version/10.0/v10_0_trigger_condition.asc` |
| 10.0.1 | public fixture | 10.0.1 | 大型 Classic 实际测试文件 | ✓ | — | — | — | — | — | hex / absolute | no internal | `real/python-can/test_data/issue_1256.asc` |
| 12.0 | public fixture | 12.0.0 | 高版本 Classic；含边界 DLC `D` fixture | ✓ | — | — | — | — | — | hex / absolute | ✓ | `real/python-can/test_data/issue_1299.asc` |
| 无版本公开夹具 | public fixture | 无 | 版本头缺失、TriggerBlock、扩展 ID、边界长度 | △ | ✓ | — | — | — | — | hex / absolute | ✓ | `real/python-can/test_data/single_frame*.asc` |

## 解析器设计提醒

- 7.5 SP3 以后仍可输出兼容 7.2 的短行，所以 `version >= 8` 不等价于一定存在 `Length`/`BitCount`/`ID =`。
- `Begin Triggerblock`/`Begin TriggerBlock`、`End TriggerBlock` 的大小写在公开夹具中并不完全一致。
- 日期首行可能带本地化星期/月名；不要把英文日期解析成功作为读取报文的前置条件。
- CAN FD 的 DLC 是编码，`DataLength` 才是随后数据字节的数量。
- `real/` 夹具可以用于宽容性/回归测试；`synthetic/` 更适合针对单一版本差异写精确断言。
