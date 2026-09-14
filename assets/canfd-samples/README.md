# M21A CAN FD 本地回归样本

本目录保存用户提供的 M21A 离线 CAN FD 解析验收样本。原始 ASC 文件较大，DBC 可能包含项目协议信息，因此两者默认被 `.gitignore` 排除，不参与普通 Git 提交。

## 文件

| 文件 | 大小（字节） | SHA-256 |
| --- | ---: | --- |
| `CANFD_TEST_FILE.asc` | 111824903 | `619B3A1DE6D7DFDCA3B2C378B4685D251E0F667434AC8661C7042B298E3E5A43` |
| `CANFD_TEST_DBC.dbc` | 71759 | `359936C10EE3630B8BF8E434CCBFFAA2B772ED5F43806FE8825BEC2023611751` |

## 已观察格式

- ASC 使用 Vector 风格 `CANFD` 数据行和 `timestamps absolute` 时间语义。
- 样本包含扩展帧、DLC 15 和 64 字节实际负载。
- 配套 DBC 包含 64 字节报文，信号位置可扩展到 0-511 bit。

该文件对是 M21A 的强制本地回归输入。若未来需要纳入远程版本库，应先确认数据授权并采用适合大文件的存储方案。

## 本地验收

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore --filter "TestCategory=M21ALocal"
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "TestCategory=M21ALocal"
```

2026-09-12 当前开发机基准：

| 路径 | 耗时 | 峰值工作集 |
| --- | ---: | ---: |
| 核心解析、两路边界信号解码及显示数据构建 | 3.88 秒 | 138.6 MiB |
| 主窗口导入、生成、PNG 与 Excel 导出 | 生成 5.15 秒；PNG 0.34 秒；Excel 1.07 秒 | 241.2 MiB |

测试会校验样本大小与 SHA-256、精确 `474509` 个 CAN FD 数据帧、跨第 8 字节边界与靠近 511 bit 的信号、完整真实点进入曲线、取消响应，以及实际 Excel/PNG 文件输出。耗时和内存只作为当前开发机记录，不作为跨机器硬阈值。
