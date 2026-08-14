using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvTemplateSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public void Save(string filePath, CsvTemplate template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);
        template.Validate();

        var node = JsonSerializer.SerializeToNode(template, Options)?.AsObject()
            ?? throw new InvalidDataException("CSV template serialization failed.");
        node.Remove(nameof(CsvTemplate.Encoding));
        File.WriteAllText(filePath, node.ToJsonString(Options));
    }

    public CsvTemplate Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        try
        {
            var template = JsonSerializer.Deserialize<CsvTemplate>(File.ReadAllText(filePath), Options)
                ?? throw new InvalidDataException("CSV 模板内容为空。");
            template.Validate();
            return template;
        }
        catch (CsvTemplateValidationException exception)
        {
            throw new InvalidDataException($"CSV 模板配置无效：{exception.Message}", exception);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("CSV 模板 JSON 格式无效。", exception);
        }
    }
}
