# Milestone 2 DBC Parser Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the DBC parsing module so the application can load a single DBC file, map it into the internal `CanDatabase` model, parse value descriptions, and decode selected Classic CAN signal values.

**Architecture:** Keep all DBC parsing behavior inside `CanDataAnalyse.Core`. UI and later log-analysis modules consume only project-owned contracts such as `IDbcParser`, `DbcParseResult`, `CanDatabase`, and `ISignalDecoder`; no WPF code or third-party parser types cross the core boundary. Prefer `DbcParserLib` through a thin adapter, with a local parser adapter reserved for environments where the package cannot be restored.

**Tech Stack:** .NET 8, C# 12, NUnit, `DbcParserLib` when NuGet restore is available, current internal domain records from milestone 1.

---

## Milestone 2 Target

里程碑 2 聚焦 DBC 解析模块，不接入主界面，不解析 ASC/CSV 日志，不生成曲线。

完成后应具备以下能力：

- 读取单个 `.dbc` 文件，支持中文路径。
- 输出项目内部统一模型 `CanDatabase`。
- 列出 Message 的 CAN ID、帧格式、名称、DLC、Transmitter。
- 识别 Vector DBC 的 `0x80000000` 扩展帧标志，将 `BO_` ID 归一化为低 29 位真实 CAN ID。
- 列出 Signal 的名称、起始位、长度、大小端、有无符号、factor、offset、min/max、unit、receiver。
- 解析 Value Table / 枚举文本并挂到对应信号或可查询结构上。
- 对给定 `CanFrame` 和 `CanSignalDefinition` 解码物理值。
- DBC Min/Max 仅作为模型参考值，解码值超范围时不丢弃。
- 对不支持的 Multiplexed Signal 给出诊断，但不作为首版解码目标。

## Non-Goals

- 不做 DBC 编辑器。
- 不支持 Environment Variables、完整 Attribute 编辑、复杂 Multiplexed Signal 解码。
- 不接入 WPF 文件选择和信号树刷新。
- 不解析 ASC/CSV 日志文件。
- 不生成曲线或统计时间序列。

## Acceptance Criteria

- `dotnet test code/CANDataAnalyse.sln` 会执行 DBC 相关 NUnit 测试。
- `assets/temp.dbc` 可以被解析，且至少能断言样例中存在 `CMOPATIBLE_2`、`Volt`、`current` 等报文/信号。
- 能解析样例 DBC 顶部的 `VAL_TABLE_ CurrentStatus`，保留中文枚举文本。
- `assets/temp2.dbc` 中带 Vector 扩展帧标志的 ID 可与 `assets/temp2.csv` 中的 29-bit ID 正确匹配。
- 能对 Intel unsigned、Intel signed 两类信号完成基础解码。
- 能对 Motorola 信号保留定义；若解码未覆盖，应通过明确测试锁定“不解码并返回诊断/不支持结果”的行为。
- `dotnet build code/CANDataAnalyse.sln` 成功。

## References

- Requirement source: `input/CAN数据分析上位机_需求与里程碑.md`, sections `5. DBC 解析需求`, `11.1 DBC 解析模块`, `里程碑 2：DBC 解析模块`.
- Sample file: `assets/temp.dbc`.
- Candidate parser package: NuGet `DbcParserLib` / EFeru DbcParser.

## File Structure

- Modify `code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj`: add parser package reference if package restore is available.
- Create `code/src/CanDataAnalyse.Core/Dbc/IDbcParser.cs`: parser boundary used by UI and later services.
- Create `code/src/CanDataAnalyse.Core/Dbc/DbcParseResult.cs`: database plus diagnostics.
- Create `code/src/CanDataAnalyse.Core/Dbc/DbcParseDiagnostic.cs`: warning/error records.
- Create `code/src/CanDataAnalyse.Core/Dbc/DbcDiagnosticSeverity.cs`: diagnostic severity enum.
- Create `code/src/CanDataAnalyse.Core/Dbc/DbcParserLibAdapter.cs`: third-party parser adapter.
- Create `code/src/CanDataAnalyse.Core/Dbc/SignalDecodeResult.cs`: single signal decode output.
- Create `code/src/CanDataAnalyse.Core/Dbc/ISignalDecoder.cs`: signal decoder boundary.
- Create `code/src/CanDataAnalyse.Core/Dbc/ClassicCanSignalDecoder.cs`: Classic CAN bit extraction and physical value conversion.
- Create `code/tests/CanDataAnalyse.Core.Tests/Dbc/DbcParserContractTests.cs`: contract and diagnostic tests.
- Create `code/tests/CanDataAnalyse.Core.Tests/Dbc/DbcParserLibAdapterTests.cs`: sample DBC parsing tests.
- Create `code/tests/CanDataAnalyse.Core.Tests/Dbc/ClassicCanSignalDecoderTests.cs`: raw-to-physical value tests.

## Task 1: Parser Contracts And Diagnostics

**Files:**
- Create: `code/src/CanDataAnalyse.Core/Dbc/IDbcParser.cs`
- Create: `code/src/CanDataAnalyse.Core/Dbc/DbcParseResult.cs`
- Create: `code/src/CanDataAnalyse.Core/Dbc/DbcParseDiagnostic.cs`
- Create: `code/src/CanDataAnalyse.Core/Dbc/DbcDiagnosticSeverity.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/Dbc/DbcParserContractTests.cs`

- [ ] **Step 1: Write failing contract tests**

```csharp
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class DbcParserContractTests
{
    [Test]
    public void ParseResultExposesDatabaseAndDiagnostics()
    {
        var database = new CanDatabase(Array.Empty<CanMessageDefinition>());
        var diagnostic = new DbcParseDiagnostic(DbcDiagnosticSeverity.Warning, "W001", "Multiplexed signal is not decoded.", 12);

        var result = new DbcParseResult(database, new[] { diagnostic });

        Assert.That(result.Database, Is.SameAs(database));
        Assert.That(result.Diagnostics, Has.Count.EqualTo(1));
        Assert.That(result.Diagnostics[0].Code, Is.EqualTo("W001"));
    }
}
```

- [ ] **Step 2: Run test to verify RED**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: FAIL because `CanDataAnalyse.Core.Dbc` types do not exist.

- [ ] **Step 3: Implement contracts**

```csharp
namespace CanDataAnalyse.Core.Dbc;

public interface IDbcParser
{
    DbcParseResult ParseFile(string filePath);
}
```

```csharp
namespace CanDataAnalyse.Core.Dbc;

public enum DbcDiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}
```

```csharp
namespace CanDataAnalyse.Core.Dbc;

public sealed record DbcParseDiagnostic(
    DbcDiagnosticSeverity Severity,
    string Code,
    string Message,
    int? LineNumber);
```

```csharp
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed record DbcParseResult
{
    public DbcParseResult(CanDatabase database, IEnumerable<DbcParseDiagnostic> diagnostics)
    {
        Database = database;
        Diagnostics = diagnostics.ToArray();
    }

    public CanDatabase Database { get; }

    public IReadOnlyList<DbcParseDiagnostic> Diagnostics { get; }
}
```

- [ ] **Step 4: Run test to verify GREEN**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: PASS for existing tests plus the new contract test.

## Task 2: DBC Parser Package Boundary

**Files:**
- Modify: `code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj`
- Create: `code/src/CanDataAnalyse.Core/Dbc/DbcParserLibAdapter.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/Dbc/DbcParserLibAdapterTests.cs`

- [ ] **Step 1: Add preferred parser package**

Run:

```powershell
dotnet add code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj package DbcParserLib
dotnet restore code/CANDataAnalyse.sln
```

Expected: package restore succeeds. If restore fails because `nuget.org` is blocked, request network approval and rerun the same restore command. If package restore is still unavailable after approval, implement the same `IDbcParser` contract using a local `CustomDbcParser` in `code/src/CanDataAnalyse.Core/Dbc/CustomDbcParser.cs`; all later tests remain unchanged.

- [ ] **Step 2: Write failing sample-load test**

```csharp
using CanDataAnalyse.Core.Dbc;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class DbcParserLibAdapterTests
{
    [Test]
    public void ParseFileReadsSampleMessagesAndSignals()
    {
        var parser = new DbcParserLibAdapter();

        var result = parser.ParseFile(@"D:\aTemporaryProject\CANDataAnalyse\assets\temp.dbc");

        var message = result.Database.Messages.Single(x => x.Name == "CMOPATIBLE_2");
        Assert.That(message.Id, Is.EqualTo(577));
        Assert.That(message.Dlc, Is.EqualTo(7));
        Assert.That(message.Signals.Select(x => x.Name), Does.Contain("Volt"));
        Assert.That(message.Signals.Select(x => x.Name), Does.Contain("current"));
    }
}
```

- [ ] **Step 3: Run test to verify RED**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: FAIL because `DbcParserLibAdapter` does not exist or does not map messages yet.

- [ ] **Step 4: Implement adapter mapping**

Implement `DbcParserLibAdapter : IDbcParser`.

Adapter mapping rules:

- DBC message id <= `0x7FF` maps to `CanFrameFormat.Standard`.
- DBC message id > `0x7FF` maps to `CanFrameFormat.Extended`.
- Message fields map to `CanMessageDefinition(Id, Format, Name, Dlc, Transmitter, Signals)`.
- Signal byte order `@1` maps to `SignalByteOrder.Intel`.
- Signal byte order `@0` maps to `SignalByteOrder.Motorola`.
- Signal sign `+` maps to `IsSigned = false`.
- Signal sign `-` maps to `IsSigned = true`.
- Factor, offset, min, max, unit, receivers map directly.
- Multiplexed signal markers produce `DbcDiagnosticSeverity.Warning` with code `DBC_MULTIPLEXED_SIGNAL`.

- [ ] **Step 5: Run test to verify GREEN**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: sample DBC parser test passes.

## Task 3: Value Table Parsing

**Files:**
- Modify: `code/src/CanDataAnalyse.Core/Dbc/DbcParserLibAdapter.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/Dbc/DbcParserLibAdapterTests.cs`

- [ ] **Step 1: Write failing Value Table test**

```csharp
[Test]
public void ParseFileReadsValueTablesWithChineseText()
{
    var parser = new DbcParserLibAdapter();

    var result = parser.ParseFile(@"D:\aTemporaryProject\CANDataAnalyse\assets\temp.dbc");

    var currentStatus = result.Database.Messages
        .SelectMany(x => x.Signals)
        .Single(x => x.Name == "CurrentStatus");

    Assert.That(currentStatus.ValueDescriptions.Select(x => x.Text), Does.Contain("充电"));
    Assert.That(currentStatus.ValueDescriptions.Select(x => x.RawValue), Does.Contain(4));
}
```

- [ ] **Step 2: Run test to verify RED**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: FAIL until value descriptions are mapped.

- [ ] **Step 3: Implement value description mapping**

Map DBC `VAL_TABLE_` and signal-specific value descriptions into `CanSignalDefinition.ValueDescriptions`. For sample `assets/temp.dbc`, `CurrentStatus` must contain `4 = 充电`, `3 = 慢充`, `2 = 放电`, `1 = 预充电`, `0 = 待机`.

- [ ] **Step 4: Run test to verify GREEN**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: Value Table test passes.

## Task 4: Classic CAN Signal Decoder

**Files:**
- Create: `code/src/CanDataAnalyse.Core/Dbc/ISignalDecoder.cs`
- Create: `code/src/CanDataAnalyse.Core/Dbc/SignalDecodeResult.cs`
- Create: `code/src/CanDataAnalyse.Core/Dbc/ClassicCanSignalDecoder.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/Dbc/ClassicCanSignalDecoderTests.cs`

- [ ] **Step 1: Write failing unsigned Intel decode test**

```csharp
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Dbc;

public sealed class ClassicCanSignalDecoderTests
{
    [Test]
    public void DecodeReturnsPhysicalValueForIntelUnsignedSignal()
    {
        var decoder = new ClassicCanSignalDecoder();
        var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0x34, 0x12 });
        var signal = new CanSignalDefinition("Voltage", 0, 16, SignalByteOrder.Intel, false, 0.1, 0, 0, 6553.5, "V", Array.Empty<string>(), Array.Empty<CanValueDescription>());

        var result = decoder.Decode(frame, signal);

        Assert.That(result.IsSupported, Is.True);
        Assert.That(result.PhysicalValue, Is.EqualTo(466.0).Within(0.000001));
    }
}
```

- [ ] **Step 2: Run test to verify RED**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: FAIL because decoder types do not exist.

- [ ] **Step 3: Implement decoder contracts**

```csharp
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public interface ISignalDecoder
{
    SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal);
}
```

```csharp
namespace CanDataAnalyse.Core.Dbc;

public sealed record SignalDecodeResult(bool IsSupported, double? PhysicalValue, string? UnsupportedReason);
```

- [ ] **Step 4: Implement Intel unsigned decode**

Implement little-endian bit extraction for signals with `SignalByteOrder.Intel` and `IsSigned == false`. Convert raw value to physical value using:

```csharp
physicalValue = rawValue * signal.Factor + signal.Offset;
```

- [ ] **Step 5: Run test to verify GREEN**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: unsigned Intel decode test passes.

- [ ] **Step 6: Add signed Intel decode test**

```csharp
[Test]
public void DecodeReturnsPhysicalValueForIntelSignedSignal()
{
    var decoder = new ClassicCanSignalDecoder();
    var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0xFF });
    var signal = new CanSignalDefinition("Current", 0, 8, SignalByteOrder.Intel, true, 0.5, 0, null, null, "A", Array.Empty<string>(), Array.Empty<CanValueDescription>());

    var result = decoder.Decode(frame, signal);

    Assert.That(result.IsSupported, Is.True);
    Assert.That(result.PhysicalValue, Is.EqualTo(-0.5).Within(0.000001));
}
```

- [ ] **Step 7: Implement two's-complement signed conversion**

For signed signals, sign-extend the extracted raw value using the signal length before applying factor and offset.

- [ ] **Step 8: Add Motorola unsupported behavior test**

```csharp
[Test]
public void DecodeReturnsUnsupportedForMotorolaSignalInMilestoneTwo()
{
    var decoder = new ClassicCanSignalDecoder();
    var frame = CanFrame.CreateDataFrame(0, 0x123, CanFrameFormat.Standard, new byte[] { 0x00 });
    var signal = new CanSignalDefinition("MotorolaSignal", 0, 8, SignalByteOrder.Motorola, false, 1, 0, null, null, string.Empty, Array.Empty<string>(), Array.Empty<CanValueDescription>());

    var result = decoder.Decode(frame, signal);

    Assert.That(result.IsSupported, Is.False);
    Assert.That(result.UnsupportedReason, Is.EqualTo("Motorola signal decoding is not implemented in milestone 2."));
}
```

- [ ] **Step 9: Run all decoder tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: all decoder tests pass.

## Task 5: Parser Diagnostics And Error Handling

**Files:**
- Modify: `code/src/CanDataAnalyse.Core/Dbc/DbcParserLibAdapter.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/Dbc/DbcParserLibAdapterTests.cs`

- [ ] **Step 1: Write missing-file test**

```csharp
[Test]
public void ParseFileReturnsErrorDiagnosticForMissingFile()
{
    var parser = new DbcParserLibAdapter();

    var result = parser.ParseFile(@"D:\aTemporaryProject\CANDataAnalyse\assets\missing.dbc");

    Assert.That(result.Diagnostics.Any(x => x.Severity == DbcDiagnosticSeverity.Error && x.Code == "DBC_FILE_NOT_FOUND"), Is.True);
    Assert.That(result.Database.Messages, Is.Empty);
}
```

- [ ] **Step 2: Run test to verify RED**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: FAIL until missing file handling returns diagnostics.

- [ ] **Step 3: Implement diagnostic behavior**

Rules:

- Missing file returns empty `CanDatabase` and error diagnostic code `DBC_FILE_NOT_FOUND`.
- Parser exception returns empty `CanDatabase` and error diagnostic code `DBC_PARSE_FAILED`.
- Unsupported multiplexing returns warning diagnostic code `DBC_MULTIPLEXED_SIGNAL` and the marked signal is skipped rather than decoded as an ordinary signal.

- [ ] **Step 4: Run test to verify GREEN**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

Expected: diagnostic tests pass.

## Task 6: Final Verification

**Files:**
- Verify: `code/CANDataAnalyse.sln`
- Verify: `assets/temp.dbc`

- [ ] **Step 1: Run full tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln
```

Expected: all tests pass, and output reports the DBC parser and decoder tests were executed.

- [ ] **Step 2: Run full build**

Run:

```powershell
dotnet build code/CANDataAnalyse.sln --no-restore
```

Expected: build exits with code 0. `NU1900` vulnerability-data warnings are acceptable in this restricted-network environment.

- [ ] **Step 3: Check git status**

Run:

```powershell
cmd /c "set PATH=D:\software\Git\cmd;%PATH% && git status --short"
```

Expected: only milestone 2 implementation files and intended docs are changed or untracked.

## Self-Review Notes

- Scope is limited to DBC parsing and signal decoding primitives.
- UI integration, ASC/CSV parsing, curve generation, project persistence, and PNG export remain in later milestones.
- The plan uses `code/CANDataAnalyse.sln`, matching the reviewed milestone 1 solution file.
- The verification path uses `dotnet test`, not a custom test runner.
