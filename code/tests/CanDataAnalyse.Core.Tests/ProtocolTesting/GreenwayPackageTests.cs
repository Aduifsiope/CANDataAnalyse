using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class GreenwayPackageTests
{
    [Test]
    [Explicit("Generates the user-requested repository teaching package; normal tests must not rewrite it.")]
    public async Task MaterializeTeachingPackage()
    {
        var root = GreenwaySamples.Root; var demo = GreenwaySamples.Demo();
        Assert.That(Hash(await File.ReadAllBytesAsync(GreenwaySamples.DbcPath)), Is.EqualTo(GreenwaySamples.DbcSha));
        var demoRoot = Path.Combine(root, "demo"); Directory.CreateDirectory(demoRoot);
        await Write(Path.Combine(demoRoot, GreenwaySamples.DbcName), await File.ReadAllBytesAsync(GreenwaySamples.DbcPath));
        await Write(Path.Combine(demoRoot, "Greenway_AllFeatures.cantest.json"), TestCaseSerializer.Serialize(demo.Definition));
        await WriteText(Path.Combine(demoRoot, "Greenway_AllFeatures.asc"), GreenwaySamples.Asc(demo.Frames));
        await WriteText(Path.Combine(demoRoot, "Greenway_AllFeatures.csv"), GreenwaySamples.Csv(demo.Frames));
        var temporaryTemplate = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cantemplate");
        try { new CsvTemplateSerializer().Save(temporaryTemplate, GreenwaySamples.Template); await Write(Path.Combine(demoRoot, "Greenway_AllFeatures.cantemplate"), await File.ReadAllBytesAsync(temporaryTemplate)); }
        finally { File.Delete(temporaryTemplate); }
        await WriteJson(Path.Combine(demoRoot, "Expected.json"), new
        {
            SchemaVersion = 1, Purpose = "Handwritten expectations, not observed engine results", GreenwaySamples.DbcSha,
            ExpectedOverallVerdict = "Fail", FrameCount = demo.Frames.Count, ExpectedAssertionCount = demo.Rules.Sum(rule => rule.Expected.Count),
            ExpectedAuditCount = demo.Rules.Sum(rule => rule.Audits.Count), Rules = demo.Rules,
            Override = new { Parameter = "MinimumVoltage", Value = 59.9, ChangedRule = "32", TriggerSeconds = 32, Verdict = "Pass", Reason = "IMMEDIATE_TARGET_MATCHED" }
        });
        await WriteJson(Path.Combine(demoRoot, "Frames.json"), FramePositions(demo.Frames));
        await WriteJson(Path.Combine(demoRoot, "RunOverrides.json"), new Dictionary<string, TestOperand> { ["MinimumVoltage"] = TestOperand.Numeric(59.9) });
        var text = new StringBuilder("# Greenway 协议测试综合示例\n\n");
        text.AppendLine("**全部数据为虚构，只用于离线回放，不能当作客户协议新增的验收规则或真实 BMS 测量结果。**");
        text.AppendLine("\n## 操作步骤\n\n1. 在软件的“协议测试”窗口打开 `Greenway_AllFeatures.cantest.json`。\n2. 将本文件夹的 DBC 和 ASC 一起拖入窗口；确认载入的是这份原始 DBC。\n3. 校验后运行，先不覆盖参数。总体应为“不通过”：下面故意包含违例，不表示软件测试失败。\n4. 核对规则、实例与触发审计；使用 `Expected.json` 和 `Frames.json` 查预期原因、时间及 ASC/CSV 行号。\n5. 再运行一次，仅把 `MinimumVoltage` 覆盖为 `59.9` V。第32项在32秒由违例变通过；用例默认值保持60V，总体仍有其他故意违例。\n6. 要体验 CSV，把输入换成 `Greenway_AllFeatures.csv`，并选择同目录 `.cantemplate`。判定应与 ASC 一致，行号因表头不同而不同。\n");
        text.AppendLine("`RunOverrides.json` 是填写参考，不是当前界面提供的覆盖文件导入入口。运行结果保存在独立结果目录，可重新打开；不要把结果写回用例定义。\n");
        text.AppendLine("## 读图与演示阶段\n\n- 时间约1～35秒；ASC日历头固定为2026-10-15 12:00:00，行首是非累计的相对秒数。\n- `0x601 / BMS_SNFrameIndex` 在本样本中作为阶段编号，只用于隔离教学片段；不是建议在真实业务中用序列号帧触发充电检查。\n- 大多数规则按阶段编号触发；第31/32项另外演示真实充电许可枚举与MOS/电压关联，阶段前置用于隔离片段，所以会有预期的“不适用”实例。\n- 第34项演示消抖确认前已响应且前置冻结；第35项演示主触发值引用数值参数。\n- 禁用规则不执行；第29项从未进入99，应该显示“未触发”；第16项短脉冲只产生触发审计，不建立目标断言。\n- 50ms、100ms、500ms等自动有效期来自这份DBC；第26项演示手动20ms，第27项故意超过自动50ms。不能把数据有效期当响应期限。\n");
        text.AppendLine("## 功能与人工预期\n\n| 编号 | 功能 | 默认实例预期 | 审计 |\n| --- | --- | --- | --- |");
        foreach (var rule in demo.Rules)
            text.AppendLine($"| {rule.Code} | {rule.Feature} | {(rule.Enabled ? rule.Expected.Count == 0 ? "未触发 / 无目标断言" : string.Join("；", rule.Expected.Select(row => $"{row.Trigger}s: {row.Verdict} / {row.Reason}")) : "禁用，不执行")} | {string.Join("；", rule.Audits.Select(row => row.Kind + " / " + row.Reason))} |");
        text.AppendLine("\n## 范围说明\n\n覆盖当前可执行的四种判定、两种响应满足方式、三种重触发、两种初始处理、数值/枚举及六种数值比较、容差、AND前置、自动/手动有效期、三类参数及覆盖、禁用/未触发与证据定位。\n\n不以这个综合输入替代独立边界验证。未开放的区间比较、额外触发方式、手动0ms有效期、连续时长0、非零防抖与持续类/忽略重叠/重新计时组合仍不可运行；在线、主动发送、完整PDF/Excel报告也不属于本示例。Greenway本文件没有对应可用信号的“无周期回退”例子，不能为演示而改动原DBC；回退100ms沿用已有专项验证。\n");
        await WriteText(Path.Combine(demoRoot, "README.md"), text.ToString());

        var index = new StringBuilder("# 独立边界样本\n\n每个子目录有独立ASC、用例和人工Expected.json；DBC共用上级原始副本。时间边界取前/等于/后，差值1微秒；数值边界按DBC可表示的最小步进0.1。\n\n| 编号 | 场景 | 功能 | 预期 |\n| --- | --- | --- | --- |\n");
        var scenarios = GreenwaySamples.Boundaries().ToArray();
        foreach (var scenario in scenarios)
        {
            var path = Path.Combine(root, "boundaries", scenario.Code); Directory.CreateDirectory(path);
            await Write(Path.Combine(path, scenario.Code + ".cantest.json"), TestCaseSerializer.Serialize(scenario.Definition));
            await WriteText(Path.Combine(path, scenario.Code + ".asc"), GreenwaySamples.Asc(scenario.Frames));
            await WriteJson(Path.Combine(path, "Expected.json"), new { scenario.Code, scenario.Title, scenario.Feature, scenario.Expected, scenario.Audits, Frames = FramePositions(scenario.Frames) });
            index.AppendLine($"| {scenario.Code} | {scenario.Title} | {scenario.Feature} | {string.Join("；", scenario.Expected.Select(row => row.Verdict + "/" + row.Reason).Concat(scenario.Audits.Select(row => row.Kind + "/" + row.Reason)))} |");
        }
        await WriteText(Path.Combine(root, "boundaries", "README.md"), index.ToString());
        var inputs = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(path =>
            Path.GetFileName(path) != "Manifest.json" && Path.GetExtension(path) is ".dbc" or ".asc" or ".csv" or ".json" or ".cantemplate").Order(StringComparer.Ordinal).Select(path => new
            { File = Path.GetRelativePath(root, path).Replace('\\', '/'), Size = new FileInfo(path).Length, Sha256 = Hash(File.ReadAllBytes(path)) }).ToArray();
        await Write(Path.Combine(root, "Manifest.json"), JsonSerializer.SerializeToUtf8Bytes(new
        { SchemaVersion = 1, SourceDbc = GreenwaySamples.DbcName, GreenwaySamples.DbcSha, BoundaryCount = scenarios.Length,
            DemoRuleCount = demo.Rules.Count, DemoEnabledRuleCount = demo.Rules.Count(rule => rule.Enabled),
            DemoFrameCount = demo.Frames.Count, DemoAssertionCount = demo.Rules.Sum(rule => rule.Expected.Count), DemoAuditCount = demo.Rules.Sum(rule => rule.Audits.Count), Files = inputs }, GreenwaySamples.JsonOptions));
        TestContext.Progress.WriteLine($"Greenway package: boundaries={scenarios.Length}, demo rules={demo.Rules.Count}, frames={demo.Frames.Count}, assertions={demo.Rules.Sum(rule => rule.Expected.Count)}, audits={demo.Rules.Sum(rule => rule.Audits.Count)}");
    }

    [Test]
    public async Task VersionedInputsMatchThePackageManifest()
    {
        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(GreenwaySamples.Root, "Manifest.json")));
        Assert.That(manifest.RootElement.GetProperty("DbcSha").GetString(), Is.EqualTo(GreenwaySamples.DbcSha));
        foreach (var file in manifest.RootElement.GetProperty("Files").EnumerateArray())
        {
            var path = Path.GetFullPath(Path.Combine(GreenwaySamples.Root, file.GetProperty("File").GetString()!));
            Assert.That(Path.GetRelativePath(GreenwaySamples.Root, path), Does.Not.StartWith(".."));
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.That(bytes.Length, Is.EqualTo(file.GetProperty("Size").GetInt64()), path);
            Assert.That(Hash(bytes), Is.EqualTo(file.GetProperty("Sha256").GetString()), path);
        }
    }

    [Test]
    public async Task MaterializedCasesAndLogsMatchTheVerifiedScenarioDefinitions()
    {
        foreach (var scenario in GreenwaySamples.Boundaries())
        {
            var directory = Path.Combine(GreenwaySamples.Root, "boundaries", scenario.Code);
            Assert.That(await File.ReadAllBytesAsync(Path.Combine(directory, scenario.Code + ".cantest.json")), Is.EqualTo(TestCaseSerializer.Serialize(scenario.Definition)), scenario.Code);
            Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, scenario.Code + ".asc")), Is.EqualTo(GreenwaySamples.Asc(scenario.Frames)), scenario.Code);
        }
        var demo = GreenwaySamples.Demo(); var root = Path.Combine(GreenwaySamples.Root, "demo");
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(root, "Greenway_AllFeatures.cantest.json")), Is.EqualTo(TestCaseSerializer.Serialize(demo.Definition)));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(root, "Greenway_AllFeatures.asc")), Is.EqualTo(GreenwaySamples.Asc(demo.Frames)));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(root, "Greenway_AllFeatures.csv")), Is.EqualTo(GreenwaySamples.Csv(demo.Frames)));
    }

    private static object[] FramePositions(IReadOnlyList<GreenwayFrame> frames) => frames.Select((frame, index) => (object)new
    { frame.Key, frame.Time, CanId = $"0x{frame.Id:X}", frame.Hex, frame.Channel, frame.Direction, AscLine = index + GreenwaySamples.HeaderLines + 1, CsvLine = index + 2 }).ToArray();
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static Task WriteJson(string path, object value) => Write(path, JsonSerializer.SerializeToUtf8Bytes(value, GreenwaySamples.JsonOptions));
    private static Task WriteText(string path, string text) => Write(path, new UTF8Encoding(false).GetBytes(text));
    private static async Task Write(string path, byte[] bytes)
    {
        if (File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            throw new IOException("Refusing to overwrite a changed sample: " + path);
        await File.WriteAllBytesAsync(path, bytes);
    }
}
