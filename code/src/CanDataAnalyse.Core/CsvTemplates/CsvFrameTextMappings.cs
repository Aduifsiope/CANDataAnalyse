using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvFrameTextMappings(
    IReadOnlyList<string> StandardFrameAliases,
    IReadOnlyList<string> ExtendedFrameAliases,
    IReadOnlyList<string> DataFrameAliases,
    IReadOnlyList<string> RemoteFrameAliases,
    IReadOnlyList<string> ErrorFrameAliases)
{
    public static CsvFrameTextMappings Default { get; } = new(
        ["标准帧", "standard", "std"],
        ["扩展帧", "extended", "extend", "ext"],
        ["数据帧", "data"],
        ["远程帧", "remote", "rtr"],
        ["错误帧", "error"]);

    public void Validate()
    {
        var owners = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        AddAliases(owners, StandardFrameAliases, "标准帧");
        AddAliases(owners, ExtendedFrameAliases, "扩展帧");
        AddAliases(owners, DataFrameAliases, "数据帧");
        AddAliases(owners, RemoteFrameAliases, "远程帧");
        AddAliases(owners, ErrorFrameAliases, "错误帧");
    }

    public bool TryParseFormat(string value, out CanFrameFormat format)
    {
        var normalized = Normalize(value);
        if (Contains(StandardFrameAliases, normalized))
        {
            format = CanFrameFormat.Standard;
            return true;
        }

        if (Contains(ExtendedFrameAliases, normalized))
        {
            format = CanFrameFormat.Extended;
            return true;
        }

        format = default;
        return false;
    }

    public bool TryParseKind(string value, out CanFrameKind kind)
    {
        var normalized = Normalize(value);
        if (Contains(DataFrameAliases, normalized))
        {
            kind = CanFrameKind.Data;
            return true;
        }

        if (Contains(RemoteFrameAliases, normalized))
        {
            kind = CanFrameKind.Remote;
            return true;
        }

        if (Contains(ErrorFrameAliases, normalized))
        {
            kind = CanFrameKind.Error;
            return true;
        }

        kind = default;
        return false;
    }

    public CanFrameFormat ParseFormat(string value) =>
        TryParseFormat(value, out var format)
            ? format
            : throw new KeyNotFoundException($"无法识别帧格式别名：{value}");

    public CanFrameKind ParseKind(string value) =>
        TryParseKind(value, out var kind)
            ? kind
            : throw new KeyNotFoundException($"无法识别帧类型别名：{value}");

    private static void AddAliases(
        IDictionary<string, string> owners,
        IReadOnlyList<string>? aliases,
        string target)
    {
        if (aliases is null)
        {
            throw new CsvTemplateValidationException(
                $"{target}别名列表不能为空。");
        }

        foreach (var alias in aliases)
        {
            var normalized = Normalize(alias);
            if (normalized.Length == 0)
            {
                throw new CsvTemplateValidationException(
                    $"{target}包含空别名。");
            }

            if (owners.TryGetValue(normalized, out var existing) &&
                !string.Equals(existing, target, StringComparison.Ordinal))
            {
                throw new CsvTemplateValidationException(
                    $"别名“{alias.Trim()}”同时映射到{existing}和{target}。");
            }

            owners[normalized] = target;
        }
    }

    private static bool Contains(
        IReadOnlyList<string> aliases,
        string normalized) =>
        aliases.Any(alias => string.Equals(
            Normalize(alias),
            normalized,
            StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string? value) => value?.Trim() ?? string.Empty;
}
