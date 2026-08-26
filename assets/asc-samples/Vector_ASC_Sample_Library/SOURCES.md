# 来源、证据等级与再分发说明

## A. Vector 官方资料

1. **Logging File Format Overview**（Vector Support）  
   https://support.vector.com/sys_attachment.do?sys_id=a94857572b39329034d2f47ebe91bf2b  
   用途：确认 `.asc` 是 CANoe/CANalyzer 的 ASCII frame logging format。本文档只作为外部链接，不在本库中复制。

2. **CANoe/CANalyzer Versions and Supported Hardware**（Vector Support）  
   https://support.vector.com/sys_attachment.do?sys_id=d96fa8cd47434ed01b85ad0f316d43c5  
   用途：交叉核对工具主版本与 CAN FD 时代范围。未复制进本库。

3. **Vector supports CAN FD ISO in CANoe/CANalyzer 8.5**（Vector 新闻稿的公开镜像）  
   https://www.presseagentur.com/vector/detail.php?lang=en&pr_id=3995  
   用途：8.5 对 ISO CAN FD 的时间点交叉证据。

## B. Vector ASC 规范的可检索镜像

4. **CAN, Log & Trigger — ASC Logging Format, Version 1.4.6 (2017-03-07)**  
   https://www.scribd.com/document/1017120787/Can-Log-Trigger-Asc-Format  
   发布者标注为 Vector Informatik GmbH。检索到的内容包括：

   - v7.0 起增加 `// version`；
   - v7.1 起 split 文件可增加 `previous log file`；
   - Classic CAN 至 7.2 为短格式；7.5 起增加 `Length`/`BitCount`；8.0 起增加数值 `ID =`；
   - 7.5 SP3 起可配置 `ASCII_Format_7_2=1`；
   - v8.1 起定义 CAN FD ASC 行；
   - v8.2 SP2 起 header 时间默认包含毫秒；
   - v8.5 起支持扩展 bit timing，Classic RTR 增加 DLC；
   - `log trigger event` 自 v10.0 deprecated。

   **法律边界：**该文档声明复制/分发需要事先许可，并声明格式可能随时变化。本库不分发 PDF/文档内容，只记录链接、事实摘要，并提供原创 synthetic 测试数据。

## C. 可再分发真实文件

5. **python-can**  
   仓库：https://github.com/hardbyte/python-can  
   固定提交：https://github.com/hardbyte/python-can/tree/b4f82abede25ff83376be793a2935c41f81c3869  
   ASC 文档：https://github.com/hardbyte/python-can/blob/b4f82abede25ff83376be793a2935c41f81c3869/doc/file_io.rst  
   许可证：LGPL-3.0  
   用途：`real/python-can/test_data/` 的 12 个 ASC 文件按字节复制自 `test/data/`。

   上游将这些文件作为解析器测试数据使用，但没有逐文件声明它们均由 Vector 工具直接导出。因此 `MANIFEST.csv` 的 `real_export_status` 统一记为 `not_asserted`。

## D. 公开交叉资料（不复制附件/长文本）

6. python-can issue #1779（包含公开的 7.1.0 样例片段与格式兼容讨论）  
   https://github.com/hardbyte/python-can/issues/1779

7. Avisaro User Manual 4.0（公开手册中的 Vector CANalyzer 7.0.0 输出示例）  
   https://www.avisaro.com/files/Avisaro/40_Docu/Avisaro_40_User_Manual_210505.pdf

8. MathWorks Answers（公开的 CANalyzer 8.0.0 header/日志讨论）  
   https://www.mathworks.com/matlabcentral/answers/72313-importing-data-from-asc-file-s

9. 公开文章中的 8.2.1 Classic/CAN FD 混合 header 示例  
   https://www.cnblogs.com/johnnyzen/p/18305983

10. python-can ASC I/O 文档（明确其实现基于公开日志反向兼容，而非稳定开放标准）  
    https://python-can.readthedocs.io/en/stable/file_io.html#asc-logging-format

## 证据标签解释

- `public_fixture`：可从有许可证的公开项目获得的原始文件。
- `synthetic_spec_derived`：根据上述资料构造的原创最小语法样例。
- `real_export_status=not_asserted`：上游没有提供足够证据确认具体文件由 Vector 软件直接导出。
- `real_export_status=no`：明确为本库构造。
