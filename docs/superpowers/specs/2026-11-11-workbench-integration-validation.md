# 统一工作台 P5：综合软件验证

日期：2026-11-11。承接 P1—P4；本记录不是 M26 整体验收结论。

## 1. 范围

- 正式 WPF 主窗口、共享设备会话、三个缓存页面、正式接收/录制/注入和 ScottPlot 链路。
- 仅虚拟设备。没有连接或发送到实物总线；测试用例及临时目录均由软件场景独立创建。
- 只构建 Release、只运行本批相关测试，不运行全量测试，不提交或推送 Git。
- 增加 [统一工作台使用说明](../../user-manual/unified-workbench.md)，注入帮助的运行章节同步解释三页导航、独立 DBC 和停止语义。仅更新中文。

## 2. 新增验证

| 场景 | 核对内容 |
| --- | --- |
| 离线 ASC/CSV 后循环切页 | 30 轮三页导航后，原生成对象、信号选择、测量游标和 DBC 保留；factor=2、offset=3 的三个采样仍为 13、15、17；PNG 与 Excel 真正导出，Excel 单元格核对物理值 |
| 注入与在线曲线同时运行 | 同一物理输入分别运行“不切页”和“30 轮切页”；比较实际请求字节、目标物理值、确认/观测/截止时间和录制数量，不只比较通过标签 |
| 正式注入间隔中的实时响应 | 准备、正式步骤 1、间隔 200 ms、正式步骤 2；步骤 2 尚未发送时已经观测到响应通过；只有从前项确认起实际推进虚拟主机时间才释放下一步 |
| 隐藏曲线恢复 | 3,000 与 60,000 点分别检查实际 WPF 布局/绘制恢复，不只计时切换属性赋值 |
| 持续综合负载 | 600,000 个编号 Rx、人工录制、在线曲线、单次发送、循环切页；完整订阅逐帧核对序号和原始载荷，无遗漏和重复 |

CSV 场景通过正式匹配验证器后，将已选择模板交给现有控制器，再经正式页面生成、切页与导出；不以该场景代替 CSV 模板选择对话框的所有交互测试。

虚拟设备长测明确声明“Rx 有设备时间、Tx 无设备时间”，对应常见设备能力，不伪造发送确认的设备时间。注入对照场景则使用共同推进的虚拟主机/设备时间。原始数据和判定不因测试切页而重标时间。

## 3. 发现并修复的密集绘图问题

持续接收与在线绘图并行时，UI 曾一次等待约 87.7 秒。静态恢复 60,000 点只有几十毫秒，因此不能把故障简单归为缓存回填。

已通过 .NET 诊断客户端捕获虚拟测试宿主转储，并用 ClrMD 检查 UI 堆栈：

```text
SkiaSharp.SKCanvas.DrawPath
ScottPlot.Drawing.DrawLines
ScottPlot.Plottables.DataLogger.Render
ScottPlot.Rendering.RenderActions.RenderPlottables.Render
SkiaSharp.Views.WPF.SKElement.OnRender
System.Windows.ContextLayoutManager.UpdateLayout
System.Windows.Threading.Dispatcher.PushFrameImpl
```

问题是密集阶梯路径的抗锯齿描边在 Skia 中产生极大绘制开销，不是 CAN 接收、注入判定或导航本身耗时。

修复仅位于 `ScottPlotChartAdapter`：在线阶梯线关闭 `LineStyle.AntiAlias`，新增断点/分块线段继承相同描边策略。离线静态曲线、marker 抗锯齿、线宽、原始点、断点、坐标轴及测试时间语义均不改。水平/垂直阶梯仍由 ScottPlot 绘制，不使用降采样或按像素合并替换原始数据。

新增坐标回归逐项比较全部 10,000 点的 X/Y；实际绘制约 11.9 ms。既有断点、桥接点淘汰、marker 缩放、视口和手动 Y 轴相关回归一并执行。

实际截图另外发现：首次用代表采样建立在线结构时，单点源的默认 X 范围落在最新点之后，虽然 60,000 点已经传入 ScottPlot，画面仍接近空白。新增真实页面断言先复现 X 轴截止多出 1 秒，再在 `StartOnlineSources` 中仅当仍跟随最新时，按完整采样的最新时刻恢复 X 范围；暂停视口不跟随，Y 范围不重置。`outputs/workbench-p5/live-chart-after-navigation.png` 已实际检查，60,000 点可见，不以空白或视口外数据冒充性能通过。

## 4. 持续负载结果

同一测试宿主、同样的编号帧、缓存上限和导航/发送逻辑。修复前后的持续负载报告分别为：

- `outputs/workbench-p5/resource-soak-before-render-fix.json`
- `outputs/workbench-p5/resource-soak.json`

| 指标 | 修复前 | 修复后 |
| --- | --- | --- |
| 实际持续时间 | 94.7 s | 88.5 s |
| Rx 数量 | 600,000 | 600,000 |
| 成功执行单次发送 | 49 | 387 |
| 三页循环次数 | 8 | 344 |
| 切页阶段输入等待 P95 | 269.2 ms | 97.9 ms |
| 最大输入等待 | 87,743.9 ms | 226.0 ms |
| 导航调用 P95 | 7.5 ms | 8.4 ms |

修复后每 10 秒采样：

- 显示流水稳定为 10,000 帧上限，曲线稳定为 60,000—60,001 点（含闭区间边界）。
- 活跃订阅恒为 3：显示、录制、测试校验消费者。停止录制后仅移除录制订阅，不因切页增加订阅。
- 保留托管内存约 37.1—37.2 MiB，首次预热采样到末次采样增长 137,368 字节，约 0.13 MiB。
- 采样工作集约 518—544 MiB，句柄 1,380—1,396；这两个指标记录趋势，不将短时间波动宣称为泄漏或绝对零增长。
- 最终完整性为 Complete、入口队列归零、录制完整、显示泵无故障；通道仅配置/启动一次。

该测试按 3,000 批、每批 200 帧、请求间隔 20 ms 产生负载，实际 Windows 调度使运行约 89 秒，不伪称严格 10,000 帧/s 或精确一分钟。前 5 秒固定设备页，随后循环三页；两阶段输入 P95 的差别也包含实际绘图负载差别，不能视为纯导航开销。内存采样主动完整 GC，仅用于观察保留对象，不代表生产 GC 频率。

## 5. 结果与复跑

结果目录：`outputs/workbench-p5/test-results`。

| 记录 | 范围 | 状态 |
| --- | --- | --- |
| `chart-render-regression.trx` | 在线绘图相关，不含 M23Performance | 32/32 |
| `p5-comprehensive-final.trx` | 第一轮三页场景及持续负载的历史记录 | 5/5；最终验证以下一行组合为准，不重复累计 |
| `workbench-regression-final.trx` | 三页综合、设备/注入页面、退出交互及最终持续负载 | 28/28 |
| `help-regression-final.trx` | 注入入口及中文帮助结构 | 2/2 |

最终工作台及持续负载 28 项、绘图 32 项、帮助 2 项，共 62 项不重复的相关验证通过。没有运行全量测试，未把 P4 的 496 项再计入本批通过数。上表指标来自包含初始 X 视口修复后的最后一次运行，不将之前试运行的数据混入最终结果。

原目录执行 `dotnet build code/src/CanDataAnalyse.App/CanDataAnalyse.App.csproj -c Release --no-restore --verbosity minimal`，构建成功，0 警告、0 错误。可执行文件位于 `code/src/CanDataAnalyse.App/bin/Release/net8.0-windows10.0.19041.0/CanDataAnalyse.App.exe`。

长测用 `WorkbenchSoak` 分类且为 Explicit，普通相关回归不会无意运行它。单独复跑：

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj -c Release --no-restore -p:PlatformTarget=x64 --filter "FullyQualifiedName~WorkbenchResourceSoakTests" --logger "trx;LogFileName=resource-soak.trx" --results-directory outputs/workbench-p5/test-results --blame-hang-timeout 120s
```

实际 App 宿主场景与使用普通 Application 的细分控件测试分组执行，避免测试应用单例互相污染。测试构建显式指定 x64，与产品原生依赖的位数保持一致，不更改产品目标架构。

`outputs/workbench-p5/live-ui-stall.dmp` 为本地虚拟进程诊断文件，不提交仓库。离线导出证据在各次唯一 `exports-*` 目录，避免重复运行覆盖已有文件造成干扰。

## 6. 仍待确认

2026-11-12 用户最新安排：本节长期运行、全面故障、跨 DPI/机器和实物综合验收先暂缓，不自动继续执行，也不标为通过。当前只检查本次正常功能改动直接涉及的窗口尺寸和软件边界。

1. 小时级或更长运行、不同分辨率设备和不同机器下的性能。约 89 秒的有界资源结果不能替代长期验收。
2. 真实驱动、真实 SDK 延迟、拔线、总线错误及受控总线上的注入/业务响应综合验收。
3. 最终人工检查真实桌面/DPI 与完整操作矩阵；当前中文最小/常用尺寸、对话框 Owner、退出确认等已有自动化证据，不等于全部实物体验已验收。

生产代码核查没有创建旧 `ProtocolTestWindow` 或 `OnlineCanConsoleWindow` 的调用。两个薄包装仍只供细分与迁移对照测试承载同一 UserControl，未保留第二份界面业务实现；本批不为删除测试宿主而扩大重写大量存量测试。

## 7. 2026-11-12 复审修复：首次进入与测试迁移

用户复审确认两项问题，本轮先复现后修复，不把前述通过记录作为整体验收依据。

- 正式主窗口中，设备页未创建时先运行并选择 CAN2、接收 12 个编号帧；首次点击设备导航后，选择被写回 CAN1。新增用例修复前 CAN1 场景通过、CAN2 场景失败，错误为期望 1、实际 0。根因是选择框初始化默认索引 0 的事件被当作用户操作，写回共享会话并切换/清空显示来源。
- 设备页初始化期间不向共享工作区提交通道选择；选择框从已有 `SelectedDisplayChannelIndex` 恢复，初始化完成后保留正常手动切换行为。没有修改服务层清空规则、接收时间或驱动。
- 回归覆盖 CAN1、CAN1/CAN2 同时运行且选择 CAN2、仅 CAN2 运行。逐项核对来源、12 帧序号/载荷、返回分析页后的缓存与显示泵实例、配置/启动/发送次数，首次进入不得重置业务。
- 既有 `MainWindowRendersNoMatchStateInEnglish` 单独运行确认在旧 `MainWindow.RefreshCsvMatchStatus` 反射处空引用；改为调用真正承载该行为的 `AnalysisWorkspaceControl`，保留英文提示内容断言。仅修复测试宿主迁移，不新增英文功能或改产品文案。
- 定向结果：设备页 11/11、本地化既有回归 9/9、手动显示通道切换 1/1，共 21 项通过。结果目录 `outputs/workbench-review/test-results`，保留 `channel-before.trx`、`localization-before.trx` 和修复后的对应记录。没有运行全量测试或实物发送。
- 原 Release 输出更新，构建 0 错误；4 项 NU1900 为无法访问 NuGet 漏洞服务的网络警告，未通过关闭安全审计或隐藏警告制造零警告结果。格式检查通过，未提交或推送 Git。

以上修复不替代第 6 节待完成的小时级、真实驱动故障、DPI 和人工综合验收；界面整合仍未标记为完全验收通过。
