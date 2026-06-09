# 里程碑 6 曲线模块最终验收测试报告

## 1. 报告信息

- 项目：CANDataAnalyse
- 里程碑：里程碑 6 - 曲线模块
- 验收日期：2026-06-09
- 验收对象：当前未提交工作区
- 基准提交：`06a816d milestone 6: define charting design`
- 验收结论：通过

## 2. 验收依据

- 需求文档：`input/CAN数据分析上位机_需求与里程碑.md`
- 设计文档：`docs/superpowers/specs/2026-06-08-milestone-6-charting-design.md`
- 实施计划：`docs/superpowers/plans/2026-06-08-milestone-6-charting.md`

本次验收覆盖里程碑 6 的曲线数据处理、ScottPlot WPF 显示、交互、性能、真实样例链路和异常隔离。

以下内容按设计文档属于后续里程碑，不作为本次验收缺陷：

- 正式工作台和信号选择流程集成
- PNG 导出
- 工程保存
- 多 Y 轴
- 手动配色
- 统计面板

## 3. 验收环境

- 操作系统：Windows
- 运行时：.NET 8
- UI：WPF
- 图表组件：ScottPlot.WPF 5.1.58
- 测试框架：NUnit
- 构建配置：Debug

## 4. 构建与自动化测试

### 4.1 全解决方案构建

执行命令：

```powershell
dotnet build code\CANDataAnalyse.sln
```

结果：

- 构建成功
- 错误：0
- 警告：8
- 警告均为已知 `NU1900`，原因是无法访问 NuGet 漏洞数据源

### 4.2 全量测试

执行命令：

```powershell
dotnet test code\CANDataAnalyse.sln --no-build
```

结果：

| 测试项目 | 通过 | 失败 | NUnit 跳过 |
| --- | ---: | ---: | ---: |
| CanDataAnalyse.Core.Tests | 98 | 0 | 0 |
| CanDataAnalyse.App.Tests | 13 | 0 | 0 |
| 合计 | 111 | 0 | 0 |

测试输出中有两项测试自行报告仓库性能样例未执行，但 NUnit 汇总为 0 skipped。里程碑 6 的图表样例集成测试已另外单独执行并通过。

### 4.3 Core 图表专项测试

执行命令：

```powershell
dotnet test code\tests\CanDataAnalyse.Core.Tests\CanDataAnalyse.Core.Tests.csproj `
  --no-build `
  --filter "FullyQualifiedName~Charting" `
  --logger "console;verbosity=normal"
```

结果：22/22 通过。

覆盖内容：

- 空序列、单点和重复时间
- `NaN`、`Infinity` 和时间降序诊断
- 视窗二分查询及边界邻点
- 像素桶抽稀及尖峰保留
- 百万点普通序列和大量断点序列
- 2 秒 hold 边界及 `NaN` 断点
- 抽稀后断点使用真实相邻采样点
- cursor 最近点和等距时选择较早点
- Value Table 及 factor/offset 后的原始值语义
- 相对时间格式
- ASC、CSV、DBC、信号解码和曲线构建集成链路

百万点专项测试用时：

- 普通百万点序列：约 113 ms
- 大量 gap 的百万点序列：约 107 ms

### 4.4 App 图表专项测试

执行命令：

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj `
  --no-build `
  --filter "FullyQualifiedName~Charting" `
  --logger "console;verbosity=normal"
```

结果：13/13 通过。

覆盖内容：

- overlay 单图模式
- stacked 多子图及共享 X 轴
- 模式切换后的显隐状态
- 同名信号按 `MessageId + FrameFormat + SignalName` 隔离
- reset 只计算有效、可见信号
- 异常源诊断和有效源隔离
- cursor 只查询可见信号
- 同名信号 cursor 独立
- 鼠标释放后触发视窗重建
- 左侧常驻读值列表
- 鼠标离开后保留最后读值
- `ListBox + VirtualizingStackPanel + Recycling` 虚拟化配置

### 4.5 文件质量检查

- 31 个里程碑 6 相关源码和测试文件未发现行尾多余空白
- 已跟踪文档 `git diff --check` 通过
- XAML 随解决方案构建成功编译

## 5. 真实数据链路验收

通过 `CanDataAnalyse.ChartDemo` 切换并运行以下样例：

| 样例 | 结果 | 运行信息 |
| --- | --- | --- |
| ASC 正确性样例 | 通过 | DBC 解码后生成 3 条曲线，5 帧、15 个信号点，约 3 ms |
| CSV 正确性样例 | 通过 | DBC 解码后生成 3 条曲线，5 帧、15 个信号点，约 4 ms |
| 时间乱序诊断样例 | 通过 | 有效曲线正常显示，降序曲线不绘制，产生 1 个预期诊断 |
| 百万点性能样例 | 通过 | 1,000,000 点，实测加载约 137-173 ms |

ASC 与 CSV 样例均经过真实的日志解析、DBC 查找、信号解码和曲线数据构建链路，不是硬编码曲线结果。

## 6. WPF 交互验收

在实际运行的 ChartDemo 窗口中完成以下操作：

| 验收项 | 结果 | 说明 |
| --- | --- | --- |
| overlay / stacked 切换 | 通过 | 模式切换正常，曲线和左侧列表保持一致 |
| 多子图共享 X 轴 | 通过 | 缩放、平移和框选后各 subplot 的 X 范围同步 |
| 滚轮缩放 | 通过 | 视窗发生变化，随后按当前视窗重新渲染 |
| 拖拽平移 | 通过 | 左键和右键拖拽均进行验证，视窗和显示数据发生变化 |
| Shift 框选缩放 | 通过 | 在实际 subplot 区域框选后 X/Y 范围正确变化 |
| 双击恢复 | 通过 | 恢复到全局 0-5 秒范围 |
| “恢复全局”按钮 | 通过 | 恢复当前可见有效信号的全局范围 |
| 十字光标和当前值 | 通过 | 左侧列表显示各可见信号最近真实采样点 |
| Value Table 文本 | 通过 | 例如 `1 = Ready`、`2 = Fault` |
| 鼠标离开图表 | 通过 | 十字线隐藏，最后有效读值保留 |
| 布局稳定 | 通过 | 鼠标进入和离开前后左侧列表边界保持不变 |
| 图例隐藏信号 | 通过 | 对应曲线或 subplot 消失，行保留并显示 `--` |
| 图例恢复信号 | 通过 | 对应曲线重新显示 |
| 单位不一致提示 | 通过 | overlay 模式显示提示，但不阻止叠加 |
| 异常源隔离 | 通过 | 异常曲线不阻断有效曲线显示 |

## 7. 性能验收

百万点样例连续执行 5 次滚轮缩放和一次拖拽平移：

- 样例加载：约 137 ms
- 连续交互检查窗口：约 1.8 秒，包括自动化事件间隔和 700 ms 等待
- 交互结束后进程 `Responding=True`
- 工作集约 273.3 MB
- 显示点数由像素宽度约束，不随原始百万点数量线性增长
- 缩放和平移完成后按新视窗重新构建抽稀数据

结论：满足里程碑 6 的百万点交互和有界显示数据要求。

## 8. 需求符合性结论

| 需求类别 | 结论 |
| --- | --- |
| 多信号时间序列显示 | 满足 |
| 视窗裁剪与像素桶抽稀 | 满足 |
| 尖峰保留 | 满足 |
| hold 插值与断点 | 满足 |
| 非法数据诊断与隔离 | 满足 |
| overlay / stacked | 满足 |
| 共享 X 轴 | 满足 |
| 缩放、平移、框选和 reset | 满足 |
| cursor 与 Value Table | 满足 |
| 图例显隐与同名信号隔离 | 满足 |
| 常驻读值和稳定布局 | 满足 |
| 大量信号列表虚拟化 | 满足 |
| 百万点性能边界 | 满足 |
| ASC / CSV / DBC 真实样例链路 | 满足 |

## 9. 已知事项与剩余风险

1. `NU1900` 为网络环境导致的 NuGet 漏洞数据查询警告，不影响构建和运行。
2. 当前里程碑 6 代码仍位于未提交工作区，验收结论针对本次测试时的工作区状态。
3. 虚拟化自动化测试验证了 WPF 配置，未通过上千行 UI 实例统计实际容器数量；实现采用标准 WPF 回收虚拟化结构，风险可接受。
4. 本里程碑为独立 ChartDemo 和曲线模块，正式工作台集成属于里程碑 7。

## 10. 最终结论

全解决方案构建、全量测试、图表专项测试、真实数据链路、百万点性能以及 WPF 关键交互均通过。

未发现数据正确性、交互、崩溃、性能边界、同名信号串线或关键需求缺失等阻断问题。

**里程碑 6 最终验收结论：通过。**
