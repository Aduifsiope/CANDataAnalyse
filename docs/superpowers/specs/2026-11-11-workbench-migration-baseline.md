# 工作台迁移基线与 P1 记录

日期：2026-11-11。对应 [统一工作台重构计划](../plans/2026-11-11-unified-workbench-refactor.md) 的 P0/P1。

## 1. 备份与范围

- 分支保留 `codex/milestone-26-active-protocol-tests`，没有创建提交或推送。
- 编码前保留本地快照：`outputs/workbench-baseline/workspace-20261111-104126.zip`，约 85 MiB。
- 快照包含当时 Git 可见的已有文件及未跟踪文件，覆盖尚未提交的 M26 源码和文档；不包含被忽略的构建输出、运行结果和 `.git`。清单中的删除状态保存在 `_workbench_baseline.json`，不能把它称为远端 Git 备份。
- SHA-256：`23a4a76b23e04ebd101070a60f4262bbc5adeb4e7044e52abb05c53405d35208`。
- 本批仅 App 界面组织与相关测试；没有改动 Core/Devices 的解析、编码、时钟、注入执行和设备协议行为。

## 2. 生命周期清单

| 对象 | 资源与职责 | P1 后归属 |
| --- | --- | --- |
| `App` | 应用退出模式、共享设备组合根、控制台实例、最终设备释放 | 保持原应用级归属 |
| `MainWindow` | 导航、宿主窗口、屏幕边界/DPI、启动恢复、注入窗口关闭协调 | 保留外壳，不持有分析控制器 |
| `AnalysisWorkspaceControl` | 分析控制器、CSV 匹配/发现、导入、曲线生成、导出、保留的文件跟随代码、在线图表投影 | 独立页面，主窗口持有一个实例 |
| 分析页面计时与事件 | 50 ms 在线图表投影、原在线状态汇总计时器、语言和设备状态订阅 | 页面负责；隐藏仅暂停绘图投影，最终关闭后幂等释放 |
| `OnlineCanConsoleWindow` | 原显示查询、流水/聚合、发送、录制、配置、50 ms 刷新及状态订阅 | P2 待迁移，本批仍为原业务窗口 |
| `ProtocolTestWindow` | 用例文档与独立 DBC、执行/历史、200 ms 状态刷新、草稿恢复、运行停止和未保存确认 | P3/P4 待迁移，本批保留原业务窗口及关闭保护 |

迁移后不依赖页面 `Unloaded` 来终止业务。主窗口 `Closed` 才释放分析页面；取消 `Closing` 不释放页面。原生屏幕信息和工作区尺寸限制只留在真正的主窗口。

## 3. P1 实现

- 从原 `MainWindow.xaml/.cs` 提取 `Workspace/AnalysisWorkspaceControl.xaml/.cs`，导入/模板/选择/绘图/导出和现有控制器留在页面内，主窗口缩减为外壳职责。
- 顶部提供曲线分析、在线设备、注入测试三个固定入口。当前只有曲线分析已嵌入；另两个入口仍打开原功能窗口，没有用空白页面代替既有功能，也不宣称单窗口整合已全部交付。
- 原分析工具栏不再重复放设备和注入入口。配置项、曲线视图、CSV 匹配、状态提示和隐藏的旧追加文件跟随能力保持原约定。
- 导入、导出、模板选择和消息确认使用实际宿主窗口；外壳负责快捷键转发及拖入文件路由，成功接收的拖入只导入一次。
- 重复选择分析入口复用原页面、控制器、绘图控件及搜索状态。隐藏/最小化时停止在线图表投影计时，不取消后台生成，不清除业务模型；恢复时接续快照/增量，结构变化按需重建。
- 保留启动恢复与退出时的注入停止/保存保护；分析资源释放移动到最终关闭后，允许取消退出。

## 4. 可重复验证

| 验证 | 结果与证据 |
| --- | --- |
| 编码前曲线/主窗口/图标基线 | 129/129，`outputs/workbench-baseline/test-results/analysis-baseline.trx` |
| 新工作台初始复现 | 首 4 项因不存在分析页面而失败；未用占位控件满足断言 |
| 新工作台行为验证 | 6 项：实际嵌入、重复选择保留状态、虚构 ASC 生成物理值、隐藏时继续生成、取消/最终关闭释放 |
| 迁移后定向组合 | 154/154，`outputs/workbench-p1/test-results/analysis-migration.trx` |
| 实际窗口、导航和关闭保护 | 17/17，`outputs/workbench-p1/test-results/analysis-shell-lifecycle.trx` |
| 原主窗口语言切换的结构回归 | 原有 2 项通过，只迁移测试对象定位，未新增英文资源或英文功能 |

虚构 ASC 的三个原始值 5、6、7，DBC factor=2、offset=3，正式生成得到 13、15、17；不是预设通过结果。隐藏期间的受控加载使用原 `WorkspaceChartLoader` 完成真实样本处理，确认取消令牌未被页面隐藏触发。

虚拟运行基线复用正式注入链路的 `RealPipelinePersistsTwoItemsAndReopensPhysicalEvidence`、`AppendingManualRecordingDoesNotInvalidateItsSavedPrefix` 和 `PreparationWaitsForTheNextPeriodicStateBeforeSendingTheFormalStep`，共 4 个场景包含人工记录与注入证据共存、下一周期准备状态及结果重开。它们包含在 154 项内，不重复累计，也不代替实物验收。

中文截图已检查：

- `outputs/workbench-p1/analysis-980.png`、`analysis-1440.png`：外壳与分析布局。
- `outputs/workbench-p1/shown-analysis-980.png`：实际显示窗口中的 ScottPlot 曲线；断言适配器已包含 `SignalXY`，不只检查空白控件。

组合回归一度卡在截图辅助方法等待 Dispatcher 空闲。挂起转储显示停在 `ProtocolTestWindowTests.Render` 的空闲等待；旧布局测试留下未关闭主窗口和后台计时器。为该测试夹具补齐每项关闭清理后，同一组合 154 项通过；没有放宽产品超时或改动执行器来绕过卡住。诊断转储及序列在 `outputs/workbench-p1/test-results`。

## 5. 存量问题，不计入通过

本批单独重跑存量问题筛选共 4 项，2 通过、2 失败，记录在 `outputs/workbench-baseline/test-results/known-failures.trx`：

1. 重复用例 ID：执行视图 `Single` 查找抛出异常。属于尚未迁移的注入视图缺陷；P3 必须在保留重复 ID 诊断及禁止执行的前提下处理，不能仅取第一项掩盖歧义。
2. 原独立协议测试窗口用例：仍构造 V1/独立观察规则，被当前仅注入入口拒绝。代表旧测试契约未迁移；后续按现行 V2 使用场景保留设置与冻结断言，不恢复已经退役的执行入口。

此前扩大检查中的其他旧窗口失败没有在本批全部重跑；不得将其描述为已修复或全量回归通过。

## 6. 未完成项

- P2 设备页面、全局设备/录制/完整性摘要迁移。
- P3 注入页面及其独立 DBC/文档上下文迁移。
- P4 全应用退出、人工/测试记录和关闭失败统一收尾。
- P5 三页真实循环切换、持续高负载资源与性能对比，以及需要受控总线的实物验证。

本批只构建 Release、只运行相关筛选；没有全量测试、没有向实物发送、没有 Git 提交或推送。173 项本批相关验证通过不等于整个 M26 或统一工作台验收通过。

原 Release 输出最终构建 0 警告、0 错误；已跟踪变更格式检查通过。对照迁移前快照检查，原 63 个命名控件在外壳和分析页面中均有对应位置；未靠删除原控件或削减既有测试断言完成迁移。
