# M21B：最小在线设备抽象与虚拟适配器编码计划

日期：2026-09-14  
代码基线：`9c05a97`（M21B 计划提交）

实施分支：`codex/milestone-21b-device-abstraction`

计划状态：已实现，待代码审查与人工验收

实现验证（2026-09-14）：Devices 普通测试 40 项、Core 测试 260 项、App 测试 319 项通过；双通道 1,000,000 帧 `M21BLocal` 压力测试通过，耗时约 0.78 秒，峰值工作集约 237 MiB。

## 1. 目标

M21B 建立与厂商 SDK 无关的在线 CAN 基础层，使 M22A、M22B 只需要实现设备适配器，不再改动上层设备生命周期、双通道接收、统一时间、顺序、诊断和完整性语义。

本里程碑交付：

1. 设备枚举、打开、通道配置、启动、停止、关闭、接收、发送、状态和错误的稳定接口。
2. 同一时刻只允许一台设备在线；一台设备的 CAN1/CAN2 可独立配置和启停，并可同时收发。
3. 带设备、通道、方向、绝对时间、单调时间、批次和会话序号的统一在线帧。
4. 两个互不等待的通道接收任务，以及与 WPF 刷新完全分离的连续采集。
5. 应用队列、设备缓冲、丢帧、溢出和时钟异常的持续诊断及数据完整性锁存。
6. 可编程虚拟适配器，用自动测试验证高频接收、并发收发、断线、取消和错误传播。

M21B 不连接真实设备，不加载厂商 DLL，不在主窗口加入 CANalyst-II/USBCAN-II 连接入口。

## 2. 已冻结的技术决策

### 2.1 建立独立 Devices 工程

新增 `CanDataAnalyse.Devices` 类库并引用 `CanDataAnalyse.Core`：

```text
CanDataAnalyse.Core
        ^
        |
CanDataAnalyse.Devices <--- future vendor adapter projects
        ^
        |
CanDataAnalyse.App
```

设备接口、统一在线帧和在线会话都放在该工程。厂商 SDK 以后通过独立 Adapter 项目引用它，不能反向依赖 WPF。测试新增 `CanDataAnalyse.Devices.Tests`。

### 2.2 不复用文件跟随控制器

M12 的 `LogFollowController` 是文件尾轮询，不是设备接收接口。M21B 不修改也不复用它；M23 将在线曲线切换到统一帧流后再退役文件跟随。

### 2.3 不把在线身份塞入离线 CanFrame

M21A 的 `CanFrame` 继续表达可解码的 CAN 帧。M21B 新增 `OnlineCanFrame` 信封保存会话、适配器、设备、通道、设备时间戳域、原始设备计数、设备相对时间、批次和序号。本文原定的 PC 主时间方案已被正式需求修订取代；主机时钟只保留为应用运行诊断信息。

适配器返回不带伪时间的 `CanDeviceFrame`，并在 SDK 确实提供时附带原始设备时间戳及有效状态；会话将它转换为：

- `CanFrame.TimestampSeconds` 或后续等价字段：从该设备时间戳域首个有效计数换算出的相对秒数，供解码、曲线、记录和测试复用；时间戳无效时必须表达为不可用，不能伪造为零或 PC 时间。
- `OnlineCanFrame.DeviceTimestampRaw`：厂商返回的原始整数计数，用于复核、回绕处理和无损导出。
- `OnlineCanFrame.DeviceTimeDomainId`：标识整机共享或通道独立的时间戳域，禁止跨独立域直接计算 `DeltaT`。
- `OnlineCanFrame.HostTimestamp` 与 `HostMonotonicTicks`：仅用于操作日志、取消、等待、关闭、接收健康和软件发送调度，不参与帧业务时间排序或协议证据计算。

Classic Remote 帧需要在 `CanFrame` 增加明确工厂；CAN FD Remote 在能力校验阶段拒绝。

### 2.4 设备时间戳必须在 Adapter 边界保留

具体 Adapter 必须在 SDK 返回或回调进入应用的第一处代码保留每帧原始设备时间戳和有效标志。会话层不得等帧排队后用 PC 时间重新标记，也不得丢失厂商返回的位宽、分辨率、作用域和复位语义。

发送确认只有在 SDK 明确提供与接收帧可比较的设备发送时间戳时，才进入同一设备相对时间线。只返回发送成功而不返回设备时间戳的适配器，其发送业务时间为空；失败发送不进入统一帧流。

一个 SDK 批次中的每帧保留自己的原始设备计数。相同计数保持相同相对时间，并使用批内位置和会话序号保持稳定顺序；不人为给批内帧添加时间差。

主机单调时钟仍可为应用运行事件附加顺序和连续性诊断，但这些字段只用于运行健康；不得用它们替换、重算、平移或回写 Adapter 提供的设备时间戳和已经建立的设备相对时间。

### 2.5 接收和显示解耦

每个已启动通道拥有独立接收泵。接收泵只负责持续排空设备缓冲、接收 Adapter 已在边界打好时间戳的批次并写入入口队列，不调用 Dispatcher、不解析 DBC、不刷新图表。

统一分发器按批次进入应用的顺序分配全局 `SessionSequence`，同批次内严格保留 Adapter 返回顺序。CAN1 高负载或 UI 卡顿不得让 CAN2 停止取数。

跨通道 Adapter 返回可能因线程调度而晚于设备采样，因此 `SessionSequence` 只表达入口/发布顺序。共享同一设备时间戳域的帧可按展开后的设备相对时间排序，并以 `SessionSequence` 处理相同计数的稳定次序；属于独立时间戳域的跨通道帧不得仅凭相对时间推断物理先后或计算 `DeltaT`。

### 2.6 有界队列不得静默丢帧

所有队列都有可配置容量。入口队列无法接收完整批次时：

1. 丢弃该完整批次，不能写入半个批次。
2. 精确累计该批次帧数为应用队列溢出。
3. 将会话完整性永久锁存为 `Incomplete`。
4. 发布持续可见诊断；恢复流量后诊断不会自动清除。

M21B 不假装通过无限队列解决完整性问题。M22 实物压力测试再根据实际 SDK 批量和总线负载调整默认容量。

## 3. 模块边界

```text
ICanDeviceProvider
    enumerate/open
          |
          v
ICanDeviceConnection                IHostClock
    configure/start/stop            absolute + monotonic
    receive stamped batch               |
    send + stamped confirmation         |
          +---------------+-------------+
                          v
                  OnlineCanSession
              lifecycle / validation
              CAN1 and CAN2 pumps
              sequence / clock checks
              status / integrity latch
                          |
                          v
                  OnlineCanFrameHub
              named bounded subscriptions
                          |
             +------------+------------+
             |                         |
      complete consumer          display consumer
      recorder/test later        UI cache later
```

`OnlineCanSession` 是本里程碑的深模块。调用方只提交设备选择、通道配置和启停/发送命令；状态转换、资源释放、后台任务、排序和诊断均由模块内部完成。

## 4. 核心类型与接口

### 4.1 设备身份与能力

新增不可变类型：

```csharp
public sealed record CanAdapterDescriptor(string AdapterType, string DisplayName);

public sealed record CanDeviceDescriptor(
    string AdapterType,
    string DeviceInstanceId,
    string DisplayName,
    CanDeviceCapabilities Capabilities);

public sealed record CanDeviceCapabilities(
    int ChannelCount,
    CanProtocolCapabilities Protocols,
    IReadOnlySet<CanChannelMode> ChannelModes,
    CanBitrateCapabilities Bitrates,
    CanDeviceTimestampCapability DeviceTimestamp);

public sealed record CanDeviceTimestampCapability(
    bool ReceiveTimestampAvailable,
    bool SendConfirmationTimestampAvailable,
    ulong TickDurationNumerator,
    ulong TickDurationDenominator,
    int CounterBitWidth,
    ulong? CounterModulus,
    CanTimestampDomainScope DomainScope,
    CanTimestampResetBehavior ResetBehavior);

[Flags]
public enum CanProtocolCapabilities { ClassicCan = 1, CanFd = 2 }

public enum CanChannelMode { Normal, ListenOnly }

public enum CanTimestampDomainScope { Unknown, Device, Channel }
```

`TickDurationNumerator / TickDurationDenominator` 表示一个原始计数对应的精确秒数，例如 CANalyst-II 的 `0.1 ms` 表示为 `1 / 10000` 秒，不能先转换为浮点常量。分辨率不等于准确度或抖动；只有经过实物标定的准确度与抖动才作为其他能力字段报告。波特率能力不以一个厂商枚举暴露给上层，而使用设备无关值对象表达固定列表、范围或 Adapter 自定义校验。所有不支持的通道、协议、模式、波特率和时间能力必须在调用 Adapter 初始化前返回明确错误。

### 4.2 通道配置

```csharp
public sealed record CanChannelConfiguration(
    int ChannelIndex,
    CanProtocolType Protocol,
    int ArbitrationBitrate,
    int? DataBitrate,
    CanChannelMode Mode);
```

CAN1/CAN2 的配置、状态和取消令牌互相独立。首批真实设备只声明 Classic CAN；虚拟设备同时覆盖 Classic CAN 与 CAN FD，以证明模型不会损失 M21A 的 64 字节帧。

### 4.3 Adapter seam

```csharp
public interface ICanDeviceProvider
{
    CanAdapterDescriptor Adapter { get; }
    ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken);
    ValueTask<ICanDeviceConnection> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken);
}

public interface ICanDeviceConnection : IAsyncDisposable
{
    CanDeviceDescriptor Device { get; }
    ValueTask<CanOperationResult> ConfigureChannelAsync(
        CanChannelConfiguration configuration,
        CancellationToken cancellationToken);
    ValueTask<CanOperationResult> StartChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken);
    ValueTask<CanOperationResult> StopChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken);
    ValueTask<CanReceiveBatch> ReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken);
    ValueTask<CanSendConfirmation> SendAsync(
        CanSendRequest request,
        CancellationToken cancellationToken);
    ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(
        CancellationToken cancellationToken);
    ValueTask<CanOperationResult> CloseAsync(CancellationToken cancellationToken);
}
```

`ReceiveAsync` 允许真实 Adapter 内部使用回调、等待句柄或查询式排空。查询式实现只在确认没有数据时短暂等待；接口不暴露用户可调“接收周期”。

### 4.4 Adapter 原始帧与批次

```csharp
public sealed record CanDeviceFrame(
    uint Id,
    CanFrameFormat Format,
    CanFrameKind Kind,
    CanProtocolType Protocol,
    int DlcCode,
    ReadOnlyMemory<byte> Data,
    bool BitRateSwitch,
    bool ErrorStateIndicator,
    ulong? DeviceTimestampRaw,
    bool IsDeviceTimestampValid);

public sealed record CanReceiveBatch(
    int ChannelIndex,
    long AdapterBatchSequence,
    IReadOnlyList<CanDeviceFrame> Frames,
    int? DevicePendingFrames,
    long KnownDeviceDrops,
    long KnownDeviceOverflows);
```

工厂统一复制负载并验证 ID、格式、Classic/FD DLC、Remote 约束和 64 字节上限。不能让厂商 Adapter 各自重复一套校验。

### 4.5 统一在线帧

```csharp
public sealed record OnlineCanFrame(
    Guid SessionId,
    string AdapterType,
    string DeviceInstanceId,
    int ChannelIndex,
    CanFrameDirection Direction,
    ulong? DeviceTimestampRaw,
    string? DeviceTimeDomainId,
    long? DeviceTimeEpoch,
    TimeSpan? DeviceRelativeTime,
    long AdapterBatchSequence,
    int BatchIndex,
    long SessionSequence,
    CanFrame Frame);
```

约束：

- `SessionSequence` 在一个在线会话中唯一且严格递增，接收与成功发送共用同一序列。
- `Frame.Channel`、`Frame.Direction` 与信封一致。
- 同批次帧分别保留 SDK 提供的原始设备计数；相同计数不人为递增时间。
- `DeviceRelativeTime` 只由同一 `DeviceTimeDomainId`、同一时间纪元中的原始设备计数和能力声明换算；无有效设备计数时为 `null`。
- `Frame.TimestampSeconds` 复用 `DeviceRelativeTime` 时不得损失原始计数或伪造不可用时间；若现有 Core 类型无法表达不可用，必须先扩展模型，不能用 `0` 或 PC 时间代替。
- 不按 CAN ID 合并帧；设备、通道、ID 和格式共同保留完整身份。

### 4.6 操作结果和错误翻译

预期设备错误使用稳定代码，不把厂商异常字符串传播到上层：

```csharp
public sealed record CanOperationResult(
    bool Succeeded,
    CanDeviceError? Error);

public sealed record CanDeviceError(
    CanDeviceErrorCode Code,
    string AdapterErrorCode,
    string DiagnosticMessage,
    bool IsRecoverable);
```

错误码至少包含：设备不存在、设备忙、未打开、通道越界、配置不支持、通道状态错误、接收失败、发送失败、设备断开、驱动溢出、应用队列溢出、已取消和内部错误。

厂商原始错误码保留用于诊断，本地化显示文字由 App 层负责，Devices 层不返回中文 UI 文案。

## 5. 生命周期与并发模型

### 5.1 状态机

设备状态：

```text
Closed -> Opening -> Open -> Closing -> Closed
                    \-> Faulted -> Closing -> Closed
```

通道状态：

```text
Unconfigured -> Configured -> Starting -> Running -> Stopping -> Configured
                                  \-> Faulted -> Stopping/Closed
```

规则：

- 一个 `CanDeviceSessionManager` 最多持有一个 Active Session，不使用全局静态锁。
- 只有 `Configured` 通道可以启动，只有 `Running` 通道可以接收和发送。
- 重配运行中的通道必须先停止；M21B 不做隐式停止/重启。
- Stop 和 Close 可重复调用且不会重复释放句柄。
- 任一通道故障不自动停止另一通道；设备级断开才终止全部通道。
- 关闭顺序固定为：禁止新命令、取消接收泵、等待泵退出、停止通道、关闭设备、完成所有订阅。

### 5.2 双通道接收

每个运行通道一个长生命周期 Task：

```text
while running:
    batch = await adapter.ReceiveAsync(channel)
    if batch has frames:
        enqueue whole stamped batch immediately
    else:
        adapter-specific wait occurs inside Adapter
```

CAN1/CAN2 不共享接收锁。统一分发器是单写序号点，只执行轻量校验、设备时间戳域换算、计数和分发，不能进行 DBC 解码或 UI 更新。

### 5.3 发送

`OnlineCanSession.SendAsync`：

1. 验证会话、通道、能力、协议、ID、DLC 和通道模式。
2. 调用 Adapter 发送。
3. Adapter 在 SDK 返回成功后保留 SDK 明确提供的设备发送时间戳；没有可比较的设备发送时间戳时，发送业务时间保持不可用，PC 单调时间只用于调度与运行审计。
4. 成功确认进入统一帧流并分配 `SessionSequence`；失败只更新发送诊断。

同一物理设备连接上的配置、启动、停止和发送命令使用一个命令门串行进入 Adapter。公共 API 允许多个调用方并发提交，但不会让两个通道同时进入厂商 SDK 的发送函数；这是兼容未知厂商线程安全约束的明确设计，不代表 CAN1/CAN2 接收被串行化。M22 只有在实物 SDK 明确声明并经过压力验证后，才能放宽为并行发送。

M21B 只实现单帧发送契约、并发提交正确性和 Adapter 串行边界测试，不提供发送按钮、解锁、周期调度、DBC 编码或停止全部发送；这些属于 M22。

## 6. 帧流、背压与完整性

新增 `OnlineCanFrameHub` 管理命名订阅：

```csharp
public interface IOnlineCanFrameSource
{
    OnlineCanFrameSubscription Subscribe(
        string consumerName,
        int capacity,
        OnlineFrameDeliveryClass deliveryClass);
}

public enum OnlineFrameDeliveryClass
{
    Complete,
    Display
}
```

- `Complete` 用于未来记录器和协议测试。溢出意味着数据完整性损坏，必须锁存并报告。
- `Display` 用于未来 UI 缓存。它可以丢弃自己的旧显示项，但不能改变设备接收、会话累计计数或 Complete 消费者的数据。
- 每个订阅独立队列；慢 UI 不阻塞完整消费者。
- 订阅必须显式 Dispose；会话关闭后 Reader 正常完成或携带明确故障。

M21B 自动测试至少创建一个 Complete 消费者和一个故意阻塞的 Display 消费者，证明 UI 落后不降低设备接收计数。

会话完整性：

```csharp
public enum CanSessionIntegrity
{
    Complete,
    Incomplete,
    DeviceTimeContinuityLost
}
```

设备丢帧、驱动溢出、入口队列溢出或 Complete 订阅溢出会永久进入 `Incomplete`。原始设备计数发生无法解释的倒退、清零或跳变时进入 `DeviceTimeContinuityLost`，建立新的时间纪元，并使跨纪元的时间判断不可用。电脑休眠或主机单调时钟异常进入应用运行健康诊断；若同时造成接收缺失则锁存 `Incomplete`，但不得改写设备相对时间。状态不会因后续恢复而自动变回 Complete。

## 7. 时钟与顺序

### 7.1 设备时间戳换算

每个已打开设备依据 `CanDeviceTimestampCapability` 建立一个或多个时间戳域。设备级作用域的 CAN1/CAN2 共用零点、展开计数和时间纪元；通道级作用域为每个通道分别建立，禁止跨域直接计算 `DeltaT`。

换算以原始整数计数和 `TickDurationNumerator / TickDurationDenominator` 的精确比例完成。只有最终显示或既有 API 边界需要时才转换为 `TimeSpan` 或浮点秒，且原始计数始终保留。界面小数位依据设备时间戳分辨率决定，不把显示位数解释为准确度。

### 7.2 回绕、复位与不可用时间

设备时间戳域按同一域内的原始接收顺序检查：

- 原始计数递增：按精确比例换算为相对时间。
- 原始计数相同：合法，时间保持相同，顺序由 `SessionSequence` 决定。
- 已声明有限位宽或模数且符合连续运行中的正常回绕：展开为连续计数并累计回绕次数。
- 已知设备或通道重新初始化导致计数清零：结束旧时间纪元并建立新纪元。
- 无法解释的倒退、清零或跳变：产生持续诊断、建立新时间纪元，跨纪元 `DeltaT`、超时和协议判定不可用。
- 时间戳无效或缺失：保留帧，但 `DeviceRelativeTime` 为空，不使用 PC 时间补齐。

### 7.3 主机运行时钟

生产实现仍可使用 `DateTimeOffset.Now` 记录操作日志，使用 `Stopwatch.GetTimestamp()` 实现取消、等待、关闭、接收健康和软件发送调度。虚拟实现可精确推进以测试这些运行机制。主机时钟异常只影响应用运行健康，不修改已采集帧，不回写后续帧设备时间，也不作为帧排序、曲线、记录或协议证据时间。

## 8. 状态快照

`OnlineCanSession.GetSnapshot()` 返回不可变快照，UI 以后按自己的节奏读取：

```csharp
public sealed record CanChannelStatusSnapshot(
    int ChannelIndex,
    CanChannelState State,
    double ReceiveFramesPerSecond,
    long TotalReceivedFrames,
    long TotalTransmittedFrames,
    DateTimeOffset? LastReceiveTime,
    long IngressQueueDepth,
    int? DevicePendingFrames,
    long KnownDeviceDrops,
    long KnownDeviceOverflows,
    long ApplicationQueueOverflows);
```

帧率采用最近 1 秒滑动计数，不启动 DispatcherTimer。快照还包含设备状态、时间源说明、单调频率、完整性状态、最近错误和未确认的持续诊断。

## 9. 虚拟适配器

新增 `VirtualCanDeviceProvider` 与 `VirtualCanDeviceConnection`，由脚本对象驱动，不读取文件、不依赖 WPF：

```csharp
VirtualDeviceScenario
    .WithTwoChannels()
    .WithCapabilities(...)
    .EnqueueReceiveBatch(channel, frames, delay)
    .SetSendResult(channel, result)
    .ReportDeviceOverflow(channel, count)
    .DisconnectAfter(...)
```

虚拟 Adapter 必须支持：

- 枚举 0/1/多台虚拟设备。
- 两通道独立配置和启停。
- 可控批次、批内顺序、空读、等待和高频连续输入。
- 成功/失败发送以及发送确认时间。
- 设备断开、通道错误、设备丢帧、缓冲溢出和取消。
- Classic、Remote 和 64 字节 CAN FD 帧。
- 确定性 Fake Clock，测试不依赖 `Thread.Sleep` 判断正确性。

虚拟适配器属于生产工程中的受控测试工具，M22 可继续用它验证上层回归；它不出现在正式主窗口设备列表。

## 10. 与现有应用的集成边界

M21B 对主应用只增加组合根，不交付在线业务界面：

- `CanDataAnalyse.App` 可以引用 `CanDataAnalyse.Devices`，但 MainWindow 不出现真实设备入口。
- 增加内部 `OnlineCanCompositionRoot`，证明 App 可创建 Manager 和 Virtual Provider，且没有反向依赖。
- 不把在线帧写入当前离线 `MainWorkspaceController`。
- 不修改离线 DBC、ASC/CSV、曲线、Excel、PNG 和实时文件跟随行为。
- 不增加在线原始帧列表、在线曲线缓存或 ASC 记录；它们在 M23 作为帧流消费者实现。

如果需要人工观察，使用独立的测试/诊断程序或自动测试输出状态快照，不把临时调试控件放入正式主窗口。

M22/M23 的界面拓扑已在《在线 CAN 主工作台与设备控制台界面设计》中暂定：主窗口继续承担统一曲线分析，在线设备管理使用非模态、单实例子窗口。设备会话归应用级服务所有，不归任何 Window 所有。M21B 的接口和生命周期必须支持该设计，禁止引入应用级“离线分析/在线监测”互斥模式。

## 11. TDD 实施顺序

### 阶段 1：工程和帧语义

新增：

- `code/src/CanDataAnalyse.Devices/CanDataAnalyse.Devices.csproj`
- `code/tests/CanDataAnalyse.Devices.Tests/CanDataAnalyse.Devices.Tests.csproj`
- solution 项目引用和分组。
- 身份、能力、配置、原始帧、在线帧和错误类型。

先写测试：

- Standard/Extended ID 边界。
- Classic 0-8 字节、Remote 0-8 DLC、FD DLC 0-15/0-64 字节。
- 64 字节 M21A 帧往返不丢 BRS、ESI、DLC 和 payload。
- 非法协议、DLC、Remote FD、通道和配置在 Adapter 调用前失败。

### 阶段 2：Adapter 接口与虚拟实现

实现 Provider、Connection、Clock 和 Virtual Scenario。

先写测试：枚举、打开、重复打开、独立配置、能力拒绝、取消、Close/Dispose 幂等以及厂商错误翻译。

### 阶段 3：会话状态机

实现 `CanDeviceSessionManager` 和 `OnlineCanSession`。

先写测试：合法/非法状态转换、一台设备限制、单通道故障隔离、设备断开终止全部通道、任意中间失败都能释放资源。

### 阶段 4：连续接收与全局顺序

实现每通道接收泵、批次入口队列和单写分发器。

先写测试：

- 同批帧共享时间，批内顺序不变。
- CAN1/CAN2 同时输入时 `SessionSequence` 唯一递增。
- 两通道相同 ID 不混合身份。
- CAN1 接收延迟或高负载不阻塞 CAN2。
- 窗口/UI 消费者不读取时接收泵仍持续运行。

### 阶段 5：发送确认

实现 `SendAsync`、成功 Tx 帧入流和失败统计。

先写测试：发送成功后才取时和入流、失败不入流、ListenOnly 禁止发送、两通道同时收发、关闭时取消未完成发送。

### 阶段 6：帧流订阅与完整性

实现命名订阅、独立有界队列、Complete/Display 交付等级和完整性锁存。

先写测试：慢 Display 不影响 Complete、任何真实丢帧有计数和持续诊断、入口批次不被部分写入、Complete 溢出永久标记不完整。

### 阶段 7：时钟与状态

实现设备时间戳能力、时间戳域换算与连续性监测，以及每通道帧率、累计数、最后设备相对时间、队列深度和快照。

先写测试：不同分辨率按精确比例换算、设备级与通道级时间戳域、正常回绕、重新初始化清零、异常倒退建立新纪元、无效时间戳不回退 PC 时间，以及相同设备计数由序号稳定排序。另验证墙上时钟或主机单调时间变化不改写设备相对时间。

### 阶段 8：集成和压力回归

补 App 组合根测试、全量回归和可重复压力场景：

- 每通道至少 500,000 帧，批量大小混合，最终计数和顺序准确。
- 一个慢 Display 消费者与一个 Complete 消费者并存。
- 运行期间并发发送、单通道停止/重启、最终设备关闭。
- 取消后 1 秒内所有后台任务退出，Reader 完成，无悬挂 Task。
- 峰值工作集记录在测试输出中；不设置依赖机器配置的脆弱硬阈值，但检查处理后队列能够归零、内存不随已消费帧数持续线性增长。

## 12. 关键测试清单

1. M21A Classic/FD `CanFrame` 兼容测试全部继续通过。
2. 虚拟设备能力不足时初始化前明确拒绝，Adapter 调用计数保持 0。
3. 单设备约束：第二个 Open 在第一个 Close 前失败，Close 后可新建会话。
4. CAN1/CAN2 独立配置、独立启停，同时接收和发送。
5. 同批 100 帧分别保留原始设备计数；相同计数拥有相同设备相对时间，序号连续且 payload 顺序不变。
6. 跨通道同 ID 保留不同通道身份，后续解码键不会碰撞。
7. SDK 提供可比较设备发送时间戳时，成功 Tx 保留该原始时间；SDK 不提供时成功 Tx 的设备相对时间为空；失败 Tx 无在线帧。
8. 接收泵不依赖 Dispatcher、图表、信号选择或界面可见性。
9. 设备已知丢帧、驱动溢出、入口溢出和 Complete 订阅溢出均可查询且锁存。
10. 适配器分别声明接收/发送时间戳可用性、精确分辨率、位宽或模数、时间戳域作用域和复位行为；不同设备常量互不复用。
11. 设备计数正常回绕连续，异常清零或倒退建立新纪元；主机时间异常或休眠不修正已采集设备时间。
12. 设备断开、测试取消和 Dispose 均无未观察异常或后台任务泄漏。

## 13. 验证命令

```powershell
dotnet test code/tests/CanDataAnalyse.Devices.Tests/CanDataAnalyse.Devices.Tests.csproj --no-restore
dotnet test code/CANDataAnalyse.sln --no-restore
dotnet build code/CANDataAnalyse.sln -c Release --no-restore
git diff --check
```

压力测试使用显式分类 `M21BLocal`，普通 CI 测试验证较小确定性场景，本地验收另行运行：

```powershell
dotnet test code/tests/CanDataAnalyse.Devices.Tests/CanDataAnalyse.Devices.Tests.csproj `
  --filter TestCategory=M21BLocal
```

## 14. 验收标准

- 上层不引用任何厂商类型、常量、句柄或 DLL。
- 虚拟 Adapter 可完整走通枚举、打开、双通道配置/启停、连续接收、发送、停止和关闭。
- 所有在线帧具有完整设备/通道/方向/时间/批次/序号身份，Classic、Remote 和 CAN FD 负载无损。
- 两通道同时高频输入时数量、批内顺序和会话序号准确，无静默丢帧。
- UI 或 Display 消费者停滞不降低设备接收任务频率。
- 任何已知丢帧、溢出、断线或时钟连续性问题都能从状态快照和诊断读取。
- 取消和关闭可重复，后台任务在限定时间内退出，无 WPF 未处理异常。
- 现有离线导入、解码、曲线和导出测试无回归。

## 15. 明确不在 M21B 实现

- CANalyst-II、USBCAN-II 或任何真实厂商 SDK/DLL。
- 正式设备连接窗口和在线主工作台。
- 发送解锁、周期发送、DBC 辅助发送和“停止全部发送”。
- 在线原始帧列表、在线曲线、ASC 记录和显示缓存。
- 协议测试、证据和报告。
- 通道自动转发、多设备并发和总线负载估算。
- 替换或删除 M12 文件实时跟随。

## 16. 分支与提交策略

计划确认后：

1. 从 `b5b8362` 创建 `codex/milestone-21b-device-abstraction`。
2. 先单独提交本计划，不夹带当前工作区已有的 `.gitignore`、`CONTEXT.md`、正式需求文档或路线草案改动。
3. 按阶段保持测试先行；实现提交在完整测试和审查完成前不合并主线。
4. M21B 验收后再冻结 M22A 的 CANalyst-II SDK 版本、位数、调用约定和部署目录。
