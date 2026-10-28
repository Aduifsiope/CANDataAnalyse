# 独立边界样本

每个子目录有独立ASC、用例和人工Expected.json；DBC共用上级原始副本。时间边界取前/等于/后，差值1微秒；数值边界按DBC可表示的最小步进0.1。

| 编号 | 场景 | 功能 | 预期 |
| --- | --- | --- | --- |
| E01 | 起点已成立忽略 | Initial false-to-true observation is required |  |
| E02 | 起点已成立触发 | Initial true is a trigger | Pass/IMMEDIATE_TARGET_MATCHED |
| E03 | 持续为真不重复触发 | One entry, not one instance per frame | Pass/IMMEDIATE_TARGET_MATCHED |
| E04 | 下降沿由条件进入表达 | Charging to No Charge is entry into the OFF condition | Pass/IMMEDIATE_TARGET_MATCHED |
| E05 | 明确退出后再次进入 | A later entry creates an independent new check | Pass/IMMEDIATE_TARGET_MATCHED；Pass/IMMEDIATE_TARGET_MATCHED |
| E06 | 同时间先假后真 | Preserve original record order | Pass/IMMEDIATE_TARGET_MATCHED |
| E07 | 同时间先真后假 | Later false cannot retroactively invent an earlier entry |  |
| E08 | 同报文目标同步解码 | Decode all signals in a frame before evaluating | Pass/IMMEDIATE_TARGET_MATCHED |
| D01 | 20ms消除抖动_1.019999 | Debounce boundary -1 us / exact / +1 us | ShortPulse/HOLD_SHORT_PULSE |
| D02 | 20ms消除抖动_1.020000 | Debounce boundary -1 us / exact / +1 us | Pass/IMMEDIATE_TARGET_MATCHED |
| D03 | 20ms消除抖动_1.020001 | Debounce boundary -1 us / exact / +1 us | Pass/IMMEDIATE_TARGET_MATCHED |
| D04 | 消除抖动结束恰好有效 | Trigger expiry includes its endpoint | Pass/IMMEDIATE_TARGET_MATCHED |
| D05 | 消除抖动超出触发有效期 | No continuity across an expired A | HoldIndeterminate/HOLD_TRIGGER_EXPIRED |
| D06 | 消除抖动未满日志结束 | EOF is not confirmation | HoldIndeterminate/HOLD_INPUT_ENDED |
| D07 | 消除抖动期间负载不足 | Invalid A cannot count as continuously true | HoldIndeterminate/HOLD_TRIGGER_INVALID |
| D08 | 消除抖动确认前已收到响应 | An independent response within debounce is retained from original t0 | Pass/RESPONSE_EXPECTED_RECEIVED |
| V01 | DBC的50ms目标有效期_49.999000 | Automatic DBC expiry boundary | Pass/IMMEDIATE_TARGET_MATCHED |
| V02 | DBC的50ms目标有效期_50.000000 | Automatic DBC expiry boundary | Pass/IMMEDIATE_TARGET_MATCHED |
| V03 | DBC的50ms目标有效期_50.001000 | Automatic DBC expiry boundary | Indeterminate/DATA_EXPIRED |
| V11 | 手动20ms目标有效期_19.999000 | Manual validity overrides the 50 ms DBC cycle | Pass/IMMEDIATE_TARGET_MATCHED |
| V12 | 手动20ms目标有效期_20.000000 | Manual validity overrides the 50 ms DBC cycle | Pass/IMMEDIATE_TARGET_MATCHED |
| V13 | 手动20ms目标有效期_20.001000 | Manual validity overrides the 50 ms DBC cycle | Indeterminate/DATA_EXPIRED |
| R01 | 限时响应_ReceiveExpectedValue_1.049999 | Response deadline -1 us / exact / +1 us | Pass/RESPONSE_EXPECTED_RECEIVED |
| R02 | 限时响应_ReceiveExpectedValue_1.050000 | Response deadline -1 us / exact / +1 us | Pass/RESPONSE_EXPECTED_RECEIVED |
| R03 | 限时响应_ReceiveExpectedValue_1.050001 | Response deadline -1 us / exact / +1 us | Violation/RESPONSE_TIMEOUT |
| R04 | 限时响应_EnterExpectedValue_1.049999 | Response deadline -1 us / exact / +1 us | Pass/RESPONSE_EXPECTED_ENTERED |
| R05 | 限时响应_EnterExpectedValue_1.050000 | Response deadline -1 us / exact / +1 us | Pass/RESPONSE_EXPECTED_ENTERED |
| R06 | 限时响应_EnterExpectedValue_1.050001 | Response deadline -1 us / exact / +1 us | Violation/RESPONSE_TIMEOUT |
| R07 | 触发前已经满足_ReceiveExpectedValue | Receive accepts a new matching sample; enter requires a false baseline | Pass/RESPONSE_EXPECTED_RECEIVED |
| R08 | 触发前已经满足_EnterExpectedValue | Receive accepts a new matching sample; enter requires a false baseline | Violation/RESPONSE_TIMEOUT |
| R09 | 零期限同时间后到响应 | A later original frame at t0 can be a new response | Pass/RESPONSE_EXPECTED_RECEIVED |
| R10 | 零期限先到缓存不算响应 | Do not use a pretrigger same-time record as a new response | Violation/RESPONSE_TIMEOUT |
| R11 | 响应期限之前日志结束 | Insufficient observation is not a protocol timeout | Indeterminate/RESPONSE_INPUT_ENDED |
| H01 | 连续保持坏值_1.019999 | The inclusive endpoint must also match | Violation/CONTINUOUS_HOLD_MISMATCHED |
| H02 | 连续保持坏值_1.020000 | The inclusive endpoint must also match | Violation/CONTINUOUS_HOLD_MISMATCHED |
| H03 | 连续保持坏值_1.020001 | The inclusive endpoint must also match | Pass/CONTINUOUS_HOLD_COMPLETED |
| H04 | 连续保持20ms成功 | Enough matching real data throughout | Pass/CONTINUOUS_HOLD_COMPLETED |
| H05 | 连续保持提前EOF | A few good samples do not prove an uncovered interval | Indeterminate/CONTINUOUS_HOLD_INPUT_ENDED |
| H06 | 连续保持期间数据失效 | Manual validity gap cannot be bridged | Indeterminate/CONTINUOUS_HOLD_DATA_EXPIRED |
| H07 | 违例结束本次但允许新触发 | No restart of the failed hold; later entry is independent | Violation/CONTINUOUS_HOLD_MISMATCHED；Pass/CONTINUOUS_HOLD_COMPLETED |
| C01 | 同帧退出与目标变坏 | A exit has priority in the same original frame | Pass/CONSTRAINT_CONDITION_EXITED |
| C02 | 早一帧违例不被退出覆盖 | An earlier bad B is terminal | Violation/CONSTRAINT_TARGET_MISMATCHED |
| C03 | 持续约束正常有限EOF | Normal end proves only the observed interval | Pass/CONSTRAINT_OBSERVATION_COMPLETED |
| C04 | 持续约束A超龄 | Expired trigger is not a definite exit | Indeterminate/CONSTRAINT_TRIGGER_EXPIRED |
| G01 | 响应等待再次触发_Independent | Independent / ignore / restart preserve separate outcomes | Violation/RESPONSE_TIMEOUT；Pass/RESPONSE_EXPECTED_RECEIVED |
| G02 | 响应等待再次触发_IgnoreOverlap | Independent / ignore / restart preserve separate outcomes | Violation/RESPONSE_TIMEOUT；OverlapIgnored/RESPONSE_OVERLAP_IGNORED |
| G03 | 响应等待再次触发_Restart | Independent / ignore / restart preserve separate outcomes | Replaced/RESPONSE_REPLACED；Pass/RESPONSE_EXPECTED_RECEIVED |
| N01 | 数值比较_Equal_59.9 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N02 | 数值比较_Equal_60 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N03 | 数值比较_Equal_60.1 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N04 | 数值比较_NotEqual_59.9 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N05 | 数值比较_NotEqual_60 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N06 | 数值比较_NotEqual_60.1 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N07 | 数值比较_Greater_59.9 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N08 | 数值比较_Greater_60 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N09 | 数值比较_Greater_60.1 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N10 | 数值比较_GreaterOrEqual_59.9 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N11 | 数值比较_GreaterOrEqual_60 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N12 | 数值比较_GreaterOrEqual_60.1 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N13 | 数值比较_Less_59.9 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N14 | 数值比较_Less_60 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N15 | 数值比较_Less_60.1 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| N16 | 数值比较_LessOrEqual_59.9 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N17 | 数值比较_LessOrEqual_60 | Physical comparison at one DBC step below / equal / above | Pass/IMMEDIATE_TARGET_MATCHED |
| N18 | 数值比较_LessOrEqual_60.1 | Physical comparison at one DBC step below / equal / above | Violation/IMMEDIATE_TARGET_MISMATCHED |
| T01 | 正负0.1V容差_Equal_59.8 | Exact decimal tolerance endpoints and outside | Violation/IMMEDIATE_TARGET_MISMATCHED |
| T02 | 正负0.1V容差_Equal_59.9 | Exact decimal tolerance endpoints and outside | Pass/IMMEDIATE_TARGET_MATCHED |
| T03 | 正负0.1V容差_Equal_60 | Exact decimal tolerance endpoints and outside | Pass/IMMEDIATE_TARGET_MATCHED |
| T04 | 正负0.1V容差_Equal_60.1 | Exact decimal tolerance endpoints and outside | Pass/IMMEDIATE_TARGET_MATCHED |
| T05 | 正负0.1V容差_Equal_60.2 | Exact decimal tolerance endpoints and outside | Violation/IMMEDIATE_TARGET_MISMATCHED |
| T06 | 正负0.1V容差_NotEqual_59.8 | Exact decimal tolerance endpoints and outside | Pass/IMMEDIATE_TARGET_MATCHED |
| T07 | 正负0.1V容差_NotEqual_59.9 | Exact decimal tolerance endpoints and outside | Violation/IMMEDIATE_TARGET_MISMATCHED |
| T08 | 正负0.1V容差_NotEqual_60 | Exact decimal tolerance endpoints and outside | Violation/IMMEDIATE_TARGET_MISMATCHED |
| T09 | 正负0.1V容差_NotEqual_60.1 | Exact decimal tolerance endpoints and outside | Violation/IMMEDIATE_TARGET_MISMATCHED |
| T10 | 正负0.1V容差_NotEqual_60.2 | Exact decimal tolerance endpoints and outside | Pass/IMMEDIATE_TARGET_MATCHED |
| S01 | 带符号电流边界_-5.1 | Signed little-endian 16-bit current and 0.1 scaling | Pass/IMMEDIATE_TARGET_MATCHED |
| S02 | 带符号电流边界_-5 | Signed little-endian 16-bit current and 0.1 scaling | Pass/IMMEDIATE_TARGET_MATCHED |
| S03 | 带符号电流边界_-4.9 | Signed little-endian 16-bit current and 0.1 scaling | Violation/IMMEDIATE_TARGET_MISMATCHED |
| S04 | 温度负40偏移 | Raw 65 is physical 25 degC | Pass/IMMEDIATE_TARGET_MATCHED |
| S05 | 枚举不等于 | Compare raw enum code with the actual DBC mapping | Pass/IMMEDIATE_TARGET_MATCHED |
| S06 | 相同信号名不同报文不串值 | 0x111 voltage must not borrow 0x101 voltage | Violation/IMMEDIATE_TARGET_MISMATCHED |
| X01 | 阈值条件进入_59.9 | Greater-than trigger must cross the threshold |  |
| X02 | 阈值条件进入_60 | Greater-than trigger must cross the threshold |  |
| X03 | 阈值条件进入_60.1 | Greater-than trigger must cross the threshold | Pass/IMMEDIATE_TARGET_MATCHED |
| P01 | 两个AND前置均成立 | Both enum and numeric preconditions must hold | Pass/IMMEDIATE_TARGET_MATCHED |
| P02 | 前置明确为假是不适用 | A false precondition is not a target failure | NotApplicable/PRECONDITION_FALSE |
| P03 | 缺前置数据无法判定 | Missing lock data is unknown, not false | Indeterminate/PRECONDITION_UNKNOWN |
| P04 | 有效假优先于另一前置未知 | Known false proves non-applicability | NotApplicable/PRECONDITION_FALSE |
| P05 | 消除抖动期间前置仍冻结在t0 | Later false gates do not rewrite t0 evidence | Pass/IMMEDIATE_TARGET_MATCHED |
| F01 | 即时同时间先到目标可用 | Already observed data at t0 is usable | Pass/IMMEDIATE_TARGET_MATCHED |
| F02 | 即时同时间后到目标不回填 | No future source-order sample can repair the immediate verdict | Violation/IMMEDIATE_TARGET_MISMATCHED |
| F03 | 缺目标数据 | No target sample is not a protocol mismatch | Indeterminate/TARGET_NO_SAMPLE |
| F04 | 短负载无法解码目标 | A valid ASC frame can still lack the target bits | Indeterminate/DECODE_INVALID |
| A01 | 数值参数含物理单位 | Number parameter is a physical voltage | Pass/IMMEDIATE_TARGET_MATCHED |
| A02 | 时长参数用于消除抖动 | Duration parameter is measured in ms | Pass/IMMEDIATE_TARGET_MATCHED |
| A03 | DBC枚举参数 | Enum parameter binds a specific signal | Pass/IMMEDIATE_TARGET_MATCHED |
