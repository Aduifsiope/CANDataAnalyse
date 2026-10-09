# M22A CANalyst-II 适配器与在线设备控制台实施计划

日期：2026-09-15

分支：`codex/milestone-22a-canalyst-ii`

基线：`f2805c6`（M21B 第六次审查通过）

## 1. 目标与边界

M22A 使用珠海创芯科技官方 SDK，将 CANalyst-II 接入 M21B 的统一设备抽象，并交付基础 Classic CAN 双通道收发和在线设备控制台。

本里程碑包含：

- 设备枚举、打开、关闭和断线诊断。
- CAN1/CAN2 独立波特率、工作模式、初始化、启动和停止。
- 双通道连续接收、单帧发送、固定负载周期发送和停止全部发送。
- 每通道发送锁、发送运行统计和明确结束原因。
- 非模态、单实例在线设备控制台；主窗口仅增加入口和状态徽标。
- 原始帧流水/监视显示、显示筛选和有界 UI 缓存。
- 官方 SDK 实物冒烟测试与双通道压力验收入口。

本里程碑不包含：

- ZLG USBCAN-II；该设备在 M22B 单独接入。
- 在线 CAN FD。
- 在线曲线、在线 DBC 实时解码和 ASC 记录；这些属于 M23。
- 滚动计数器、CRC/Checksum、协议测试步骤和报告。

## 2. SDK 基线

使用仓库内 `assets/vendor/canalyst-ii/sdk-20240911/二次开发库文件`：

- 接口文档：V2.10，2023-12-14。
- C 头文件：v2.01，2019-04-10。
- 设备类型：`VCI_USBCAN2 = 4`，覆盖 CANalyst-II。
- x64 原生库：`x64/ControlCAN.dll`。
- x64 SHA-256：`901448D561A823222E9E97A553606BD6CC2EDEEDF7159F6486A98C5CAD4F05F8`。
- 调用约定：Windows `stdcall`。

正式应用只部署 x64 库，并将其放入 `Devices/CANalyst-II/ControlCAN.dll`。适配器按绝对路径动态加载并解析导出函数，不使用应用根目录的同名 DLL 搜索，防止后续 ZLG 适配器发生库冲突。

## 3. 模块设计

### 3.1 厂商适配器

新增 `CanDataAnalyse.Devices.CanalystII`：

- `CanalystIINativeLibrary`：负责绝对路径加载、导出函数解析、位数和缺失导出诊断。
- `CanalystNativeTypes`：严格对应 `VCI_BOARD_INFO`、`VCI_CAN_OBJ` 和 `VCI_INIT_CONFIG`，自动测试结构体大小与字段偏移。
- `CanalystIIBitrateTable`：只接受官方文档列出的 Classic CAN 波特率并映射 `Timing0/Timing1`。
- `CanalystIIDeviceProvider`：通过 `VCI_FindUsbDevice2` 枚举，通过 `VCI_OpenDevice` 打开。
- `CanalystIIDeviceConnection`：实现 M21B 的 `ICanDeviceConnection`。

原生返回值按具体 SDK 函数解释：`VCI_Receive` 返回 `0` 表示本次没有读到帧，只有 `0xFFFFFFFF` 表示设备断开；其他配置、启停和发送函数的 `0` 才按对应操作失败处理。错误保留稳定应用错误码和厂商原始返回值。

### 3.2 接收与时间

- 每个通道最多一次读取 2500 帧，保持 SDK 批内顺序。
- 本节原定的“电脑本地时间为主时间源”已被正式需求修订取代；CANalyst-II 在线接收帧改用设备相对时间作为主时间源。
- `TimeFlag == 1` 时使用设备 `TimeStamp`；根据官方 SDK 定义，每个计数为 `0.1 ms`，从设备上电开始计时，并且只对接收帧有效。原始 32 位计数必须随帧保留。
- 在线会话以第一个有效设备计数为零点，使用整数计数换算相对时间；32 位计数正常回绕时扩展为连续时间，无法解释的倒退或清零开启新时间纪元并产生连续性诊断。
- CANalyst-II 适配器必须把每计数 `0.1 ms` 的时间戳分辨率、32 位回绕模数和“仅接收帧提供时间戳”作为结构化能力报告，不能由上层为其他设备写死同样参数。官方资料未明确 CAN1/CAN2 是否共享同一计数器，因此在完成受控总线实物验证前，作用域必须声明为未知并按通道隔离，禁止跨通道计算 `DeltaT`、周期或超时。`0.1 ms` 是可表达的时间粒度，不代表未经标定的绝对准确度或抖动上限。
- `VCI_Receive` 返回后仍立即调用共享 `IHostClock.Capture()`，但该时间只用于接收健康、取消和运行诊断，不写入接收帧业务时间，也不用于校准设备计数。
- `TimeFlag == 0` 的帧保留在统一帧流中，但设备相对时间为空并产生诊断，不回退到电脑本地绝对时间。
- 普通发送确认没有 CANalyst-II 设备时间戳；发送行的设备相对时间为空，自发自收返回的帧按接收帧处理。
- 空轮询不伪造接收时间；短暂等待必须可取消，不占用 WPF Dispatcher。
- SDK 不提供可靠丢帧计数时不伪造为零可信度，实物压力验收使用发送端连续计数作外部基准。

### 3.3 发送安全与调度

应用级 `OnlineCanTransmitCoordinator` 负责：

- CAN1/CAN2 独立发送锁；连接、配置、启动和重启均默认锁定。
- 只听模式始终禁止发送。
- 单帧发送和软件周期发送共用有限入口。
- 周期任务支持持续、次数、时长和启动延迟。
- 计划点超过已验证抖动容差后直接记为漏发，不追赶补发；每个漏发时刻仍作为 `Missed` 结果写入逐次审计。
- 每个计划周期记录计划序号、计划时间、SDK 提交时间、结果和错误；完整审计写入每个任务独立的临时文件后备存储，不按固定条数淘汰且不随运行时长占用无限内存。审计使用独立锁和稀疏索引分页读取，协调器全局状态锁内禁止文件读写，单页最多 5000 条。完成任务提供单项释放和“清空已完成”入口，释放时同步移除运行记录和后备文件。
- 审计持久化失败属于独立的运行完整性故障：立即停止对应周期任务，保留已经发生的发送/漏发统计，记录审计错误并把当前及尚未写入的审计项计入 dropped；不得额外增加 CAN 发送失败数。始终维持 `Planned = Succeeded + Failed + Missed` 和 `Planned = RetainedAudit + DroppedAudit`。
- 停止全部发送会取消两个通道的任务、清理未提交请求并重新锁定两通道。

CANalyst-II 首轮只声明待实物验证的软件周期参数，能力详情允许展示，但在受控总线完成最小/最大周期、步进、并发数量和最大抖动验证并固化结果前，控制台和服务层均禁止启动周期任务。硬件周期能力在确认官方 SDK 存在可验证接口后才能启用，不从 `SendType` 推测。

重新锁定通道、通道停止、明确通道驱动故障或设备断开时，协调器立即取消相应范围内正在休眠的周期任务及尚未完成的发送请求；设备断开按设备范围处理，单通道故障不得误停另一个健康通道。2026-10-09 修订：普通 `SendFailed` 不再升级为通道故障，保留接收、显示与发送权限；单次发送仅报告失败，周期发送失败仅结束对应任务并记录 `SendFailed` 原因及失败审计，不自动重试、不因可恢复标志继续周期发送。SDK 关闭失败使用独立错误类型，不能误报为设备已拔出；连接进入关闭失败故障态，清空逻辑运行通道且仅允许重试关闭，禁止继续配置、启停、收发。

### 3.4 在线设备控制台

遵循 `docs/superpowers/specs/2026-09-14-online-can-main-workspace-and-device-console-ui-design.md`：

- 非模态 `Show()`、单实例；标题栏关闭只隐藏，不断开设备。
- 顶部设备区、CAN1/CAN2 通道区、固定可见完整性状态。
- 中部原始帧监视区；右侧可折叠发送区。
- 主窗口增加“在线设备...”和独立状态徽标，`Ctrl+Shift+D` 打开或激活控制台。
- 控制台和主窗口只访问应用级服务，不互相调用控件。
- 周期发送进度通知按 100 ms 合并，任务开始、结束、停止和故障仍立即通知，避免高频发送淹没 WPF Dispatcher。
- 首次相对主窗口居中，恢复位置限制在当前显示器工作区。

## 4. TDD 实施顺序

1. 原生结构体、波特率表、枚举和能力声明。
2. 打开/关闭、双通道配置/启停和异常映射。
3. 接收帧映射、辅助设备时间、批次顺序和断线。
4. 发送帧映射、发送确认时间和失败不入流。
5. 每通道发送锁、周期调度、停止全部发送和运行统计。
6. 控制台 ViewModel 和有界原始帧缓存。
7. WPF 控制台、主窗口入口、状态同步和窗口生命周期。
8. x64 发布复制、缺 DLL/错位数诊断和实物冒烟测试。

## 5. 验证

自动验证：

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
dotnet build code/CANDataAnalyse.sln -c Release --no-restore
dotnet format code/CANDataAnalyse.sln --verify-no-changes --no-restore
git diff --check
```

显式实物测试使用 `M22AHardware` 分类，默认普通测试不打开设备：

```powershell
dotnet test code/tests/CanDataAnalyse.Devices.CanalystII.Tests/CanDataAnalyse.Devices.CanalystII.Tests.csproj \
  --filter TestCategory=M22AHardware
```

人工验收记录设备序列号、硬件/固件/驱动/接口库版本、两个通道配置、接收/发送计数、外部连续计数、错误和结论。30 分钟 500 kbit/s 与 10 分钟 1 Mbit/s 压力场景必须在 M23 的 ASC、DBC 和在线曲线消费者接入后再次执行完整上层负载验收；M22A 先完成适配器与控制台空载/监视负载验收。

## 6. 提交策略

- 计划、实现和实物验收证据分开审查。
- 不提交或改写工作区现有 `.gitignore`、`CONTEXT.md`、正式需求和路线草案改动。
- M22A 审查通过前不合并主线；M22B 从已验收 M22A 基线开始。
