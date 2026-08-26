# Vector ASC 多版本样例库

这是一个面向 **ASC 解析器回归测试、兼容性分析和格式识别** 的小型语料库。它覆盖用户指定的 pre-7.0、7.0、7.1、7.2、7.5、8.0、8.1 CAN FD、8.2、8.5、10.0，并用公开测试夹具补充 9.0、10.0.1、12.0.0 等较高版本。

## 最重要的使用约定

- `real/`：原样复制自具有明确开源许可证的公开仓库。这里的“real”表示真实存在于公开项目中的 ASC 文件，不表示上游已证明它由 Vector CANoe/CANalyzer 直接导出。
- `synthetic/`：依据公开格式资料手工构造的最小代表性样例；每个文件都带有醒目的 `SYNTHETIC` 注释。
- 文件头的 `// version x.y.z` **不能作为唯一语法开关**。从 7.5 SP3 起可以通过 `ASCII_Format_7_2=1` 抑制 `Length`、`BitCount` 和数值 `ID` 字段，因此解析器仍应按行特征识别。
- ASC 是 Vector 工具体系中的日志格式，不是独立标准组织发布的稳定国际标准。Vector 保留修改格式的权利。

## 目录

```text
Vector_ASC_Sample_Library/
├─ real/python-can/test_data/     公开项目中的原始测试夹具
├─ synthetic/by_version/          按关键版本节点组织的最小样例
├─ LICENSES/                      第三方许可证与说明
├─ COMPATIBILITY_MATRIX.md        人类可读兼容矩阵
├─ COMPATIBILITY_MATRIX.csv       机器可读矩阵
├─ MANIFEST.csv                   逐文件来源/性质/特征清单
├─ SOURCES.md                     资料来源与法律边界
├─ tools/validate_corpus.ps1      离线静态校验
└─ SHA256SUMS.txt                 文件完整性校验值
```

## 覆盖摘要

- Header：无版本头、`// version`、split `previous log file`
- 数值/时间：`base hex`、`base dec`、absolute、relative、日期毫秒
- Classic CAN：standard ID、extended ID (`x`)、Rx/Tx、RTR、Error Frame
- 7.5+：`Length`、`BitCount`
- 8.0+：行尾数值 `ID =`
- CAN FD：BRS、ESI、DLC/DataLength、8/12/64 字节、extended ID、FD remote、FD Error Frame
- 8.5：ISO CAN FD CRC 表示、扩展 bit-timing 字段、Classic RTR 的 DLC
- Internal events：Begin/End TriggerBlock、Start of measurement、Statistic、status、TriggerEvent
- 高版本公开夹具：9.0.0、10.0.1、12.0.0

完整映射见 `COMPATIBILITY_MATRIX.md`。

## 推荐测试策略

1. 先解析三行基础 header；允许空白数量、大小写和本地化日期存在差异。
2. 把 `// version` 当作提示和诊断信息，不要只按版本选择固定列数。
3. 逐行识别 `CANFD`、`ErrorFrame`、`Statistic:`、trigger/status 等事件，再解析对应语法。
4. 对 Classic CAN，按 `d`/`r` 分支，并把 `Length`、`BitCount`、`ID =` 当成可选尾部字段。
5. 对 CAN FD，使用 `DataLength` 决定数据字节数，不要把 DLC 直接当作字节数。
6. 用 `MANIFEST.csv` 选择测试集合；用 `SHA256SUMS.txt` 检查文件是否被修改。

## 校验

在 PowerShell 中从本目录运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\validate_corpus.ps1
```

校验器检查目录覆盖、synthetic 标记、关键版本特征、CAN FD 数据字节数、基础文件头和 CRLF 行尾。它不是 Vector 官方语法验证器。

## 许可

- `synthetic/`、元数据和校验脚本：见 `LICENSE-SYNTHETIC.md`（CC0-1.0）。
- `real/python-can/`：LGPL-3.0；见 `LICENSES/python-can-LGPL-3.0.txt`。
- Vector 规范没有打包；只在 `SOURCES.md` 中记录链接与使用限制。

## 已知局限

- 公开网络上很难找到同时具备“版本明确、来源可核验、许可允许再分发”的早期实际导出文件，因此 7.x/8.x 的缺口使用 synthetic 样例补齐。
- synthetic 文件验证的是代表性语法，不声称复刻特定 CANoe service pack 的全部输出。
- python-can 测试夹具中存在故意混合旧/新行形态或边界值的文件；这对健壮性测试有价值，但不能据此推断 Vector 某一版本的唯一输出。

资料检索日期：2026-08-20 至 2026-08-21。
