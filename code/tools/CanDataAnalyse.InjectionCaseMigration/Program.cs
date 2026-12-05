using System.Text;
using System.Text.Json;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Injection;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 2)
{
    Console.Error.WriteLine("用法：<新输出目录> <原用例.cantest.json> [其他原用例.cantest.json ...]");
    return 2;
}

var destination = Path.GetFullPath(args[0]);
if (Directory.Exists(destination) || File.Exists(destination))
{
    Console.Error.WriteLine("输出目录已存在，不覆盖。");
    return 2;
}

var sources = args.Skip(1).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
Directory.CreateDirectory(destination);
var report = new List<object>();
var failures = 0;
foreach (var (source, index) in sources.Select((source, index) => (source, index + 1)))
{
    try
    {
        if (!source.EndsWith(".cantest.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("仅转换明确指定的 .cantest.json 注入用例。");
        var original = File.ReadAllBytes(source);
        using var old = JsonDocument.Parse(original.AsMemory(HasBom(original) ? 3 : 0));
        var converted = TestCaseSerializer.ConvertLegacyInjectionCase(original);
        var name = Path.GetFileName(source);
        var backup = Path.Combine(destination, "original", index.ToString("D3"), name);
        var output = Path.Combine(destination, "converted", index.ToString("D3"), name);
        var definition = TestCaseSerializer.Deserialize(converted);
        if (definition.Rules.Count > 0) throw new InvalidDataException("非纯注入用例，未转换。");
        WriteNew(backup, original);
        WriteNew(output, converted);
        var saved = TestCaseSerializer.Deserialize(File.ReadAllBytes(output));
        var oldTests = old.RootElement.GetProperty("InjectionSuite").GetProperty("Tests").EnumerateArray().ToArray();
        if (saved.Id != old.RootElement.GetProperty("Id").GetGuid() || saved.Dbc != definition.Dbc ||
            !saved.InjectionSuite!.Tests.Select(test => (test.Id, test.Enabled, test.Responses.Count, Anchor: test.Responses.FirstOrDefault()?.TriggerStepId))
                .SequenceEqual(oldTests.Select(test =>
                {
                    var present = test.TryGetProperty("Response", out var response) && response.ValueKind != JsonValueKind.Null;
                    return (test.GetProperty("Id").GetGuid(), test.GetProperty("Enabled").GetBoolean(),
                        present ? 1 : 0, present ? (Guid?)response.GetProperty("TriggerStepId").GetGuid() : null);
                })))
            throw new InvalidDataException("转换后读回核对失败。");
        var issues = new List<string>();
        if (saved.Dbc is not { } binding) issues.Add("未绑定 DBC");
        else
        {
            var relative = binding.RelativePath ?? binding.FileName;
            var dbc = ContainedPath(Path.GetDirectoryName(source)!, relative);
            if (dbc is null || !File.Exists(dbc)) issues.Add("未找到绑定的 DBC");
            else
            {
                var dbcBytes = File.ReadAllBytes(dbc);
                if (!string.Equals(TestCaseSerializer.ContentHash(dbcBytes), binding.Sha256, StringComparison.OrdinalIgnoreCase))
                    issues.Add("DBC 哈希不符，未复制");
                else
                {
                    var target = ContainedPath(Path.GetDirectoryName(output)!, relative)!;
                    WriteNew(target, dbcBytes);
                    WriteNew(ContainedPath(Path.GetDirectoryName(backup)!, relative)!, dbcBytes);
                    var actualHash = TestCaseSerializer.ContentHash(File.ReadAllBytes(target));
                    if (!string.Equals(actualHash, binding.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("输出 DBC 哈希读回核对失败。");
                    var database = new CustomDbcParser().ParseFile(target).Database;
                    var preflight = BmsInjectionSuitePreflight.Prepare(saved, database, actualHash);
                    issues.AddRange(preflight.Issues.Select(issue => $"{issue.FieldPath}: {issue.Code}"));
                }
            }
        }
        report.Add(new { 原文件 = source, 转换文件 = output, 原始备份 = backup, 用例数 = saved.InjectionSuite.Tests.Count,
            响应检查数 = saved.InjectionSuite.Tests.Sum(test => test.Responses.Count), Dbc哈希 = saved.Dbc?.Sha256, 启用用例数 = saved.InjectionSuite.Tests.Count(test => test.Enabled),
            预检通过 = issues.Count == 0, 问题 = issues });
    }
    catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
    {
        failures++;
        report.Add(new { 原文件 = source, 转换失败 = error.Message });
    }
}
File.WriteAllText(Path.Combine(destination, "migration-report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions
{
    WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
}));
Console.WriteLine($"已转换 {report.Count - failures} 个，失败 {failures} 个。详见 migration-report.json。");
return failures == 0 ? 0 : 1;

static bool HasBom(byte[] bytes) => bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });

static string? ContainedPath(string root, string relative)
{
    if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
    var full = Path.GetFullPath(relative, root);
    var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
    return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
}

static void WriteNew(string path, byte[] bytes)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    output.Write(bytes);
}
