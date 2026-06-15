# 里程碑 3 CSV 模板模块实施计划

> **执行要求：** 使用 `superpowers:executing-plans` 按任务执行；功能代码严格遵循 TDD，先看到测试因缺少功能而失败，再写最小实现。

**目标：** 实现可保存/加载的 CSV 模板、单列与多列 Data、可配置时间和 ID 格式、当前 GBK 样例的前 N 行预览解析，以及可操作的 WPF 双栏模板编辑器。

**架构：** Core 项目负责模板模型、验证、JSON 持久化、结构化 CSV 行读取、字段转换和诊断。App 项目负责应用程序根目录下 `Templates` 模板库、内置模板选择窗口、CSV 样例文件对话框、编辑状态、调用 Core 和展示结果，不重复解析规则。

**技术栈：** .NET 8、C# 12、WPF、System.Text.Json、NUnit。

---

### 任务 1：模板模型与验证

**文件：**
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplate.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvColumnMappings.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateEnums.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateValidationException.cs`
- 测试：`code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateTests.cs`

- [ ] 编写失败测试：当前样例模板包含 GBK、逗号、1 行表头及第 2 至第 8 列映射。
- [ ] 运行目标测试，确认因类型不存在而失败。
- [ ] 实现不可变模板模型及 `CreateCurrentSampleTemplate()`。
- [ ] 编写失败测试：空名称、空分隔符、负表头行、必填列小于 1、重复列映射被拒绝。
- [ ] 实现 `Validate()`，返回可直接显示的中文错误信息。
- [ ] 运行全部 Core 测试。

### 任务 2：JSON 保存与加载

**文件：**
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateSerializer.cs`
- 测试：`code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateSerializerTests.cs`

- [ ] 编写失败测试：模板保存后重新加载，所有配置保持一致，枚举写为名称。
- [ ] 运行目标测试，确认因序列化器不存在而失败。
- [ ] 使用 `System.Text.Json` 实现缩进 JSON、字符串枚举、保存和加载。
- [ ] 编写失败测试：损坏 JSON 和无效模板加载时抛出明确异常。
- [ ] 实现异常包装和加载后验证。
- [ ] 运行全部 Core 测试。

### 任务 3：CSV 预览解析与诊断

**文件：**
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvRecordReader.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvPreviewParser.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvPreviewResult.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvPreviewRow.cs`
- 创建：`code/src/CanDataAnalyse.Core/CsvTemplates/CsvPreviewFailure.cs`
- 测试：`code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvPreviewParserTests.cs`

- [ ] 编写失败测试：结构化读取支持引号字段、双引号转义和字段中的分隔符。
- [ ] 实现逐字符 CSV 状态机，不使用 `string.Split`。
- [ ] 编写失败测试：`13:01:27.906.0` 忽略末段，并覆盖相对数值、日期时间、仅时间和 Unix 时间戳。
- [ ] 实现可配置时间格式、秒/毫秒/微秒单位和相对时间换算。
- [ ] 编写失败测试：解析十六进制/十进制 ID、标准/扩展帧、十进制或十六进制 DLC、紧凑或空格分隔单列 Data、多列 Data。
- [ ] 实现字段解析和 `CanFrame.CreateDataFrame` 调用。
- [ ] 编写失败测试：无效时间、ID、DLC、Data 和 DLC/Data 不一致产生字段级诊断，最多保留 20 条。
- [ ] 实现逐行容错、计数和诊断限制。
- [ ] 编写失败测试：使用内置 GBK 模板预览 `assets/temp.csv` 前 100 行。
- [ ] 实现 GBK 编码注册和文件读取。
- [ ] 运行全部 Core 测试。

### 任务 4：WPF CSV 模板编辑器

**文件：**
- 创建：`code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml`
- 创建：`code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml.cs`
- 创建：`code/src/CanDataAnalyse.App/CsvTemplates/CsvPreviewRowViewModel.cs`
- 修改：`code/src/CanDataAnalyse.App/MainWindow.xaml`
- 修改：`code/src/CanDataAnalyse.App/MainWindow.xaml.cs`

- [ ] 构建双栏窗口：左侧基础配置、通道/方向/Data0..Data7 列序号和时间/ID/Data 格式；右侧选择 CSV、100/1000/5000 行预览、结果表格和底部诊断。
- [ ] 以 `AppContext.BaseDirectory\Templates` 作为唯一用户模板目录；目录不存在时自动创建，只扫描第一层 `*.cantemplate`。
- [ ] 实现内置模板选择窗口，显示模板名称、文件名和有效性状态，提供刷新、确认和取消；无效模板不可确认。
- [ ] 实现新建、打开模板、复制内置模板、保存、另存为；打开使用内置选择窗口，保存和另存为只能写入模板目录，不显示任意路径文件选择器。
- [ ] 模板目录创建、枚举、读取或写入失败时显示中文阻断错误，不回退到其他目录。
- [ ] 实现测试解析命令，配置错误和文件错误弹窗，行错误仅显示在诊断区。
- [ ] 将主窗口“CSV 模板”按钮连接到编辑器。
- [ ] 构建解决方案并修复所有编译错误。

### 任务 5：验收与版本管理

**文件：**
- 修改：仅限验收中发现问题的相关文件。

- [ ] 运行 `dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore`，确认全部测试通过。
- [ ] 运行 `dotnet build code/CANDataAnalyse.sln --no-restore`，确认 0 个编译错误。
- [ ] 启动 WPF 应用，手工验证模板编辑器可打开、当前 GBK 模板可预览样例、模板默认保存到应用程序根目录 `Templates`，并可通过内置选择窗口重新加载。
- [ ] 检查 `git diff --check` 和工作区差异。
- [ ] 提交里程碑 3 实现，保留 NU1900 网络警告说明。
