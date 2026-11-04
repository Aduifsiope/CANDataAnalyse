using System.Buffers;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

internal static class ProtocolResultJson
{
    public const int MaximumBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = TestCaseSerializer.CreateResultOptions();
    private static readonly ConcurrentDictionary<Type, (PropertyInfo Property, NullabilityInfo Nullability)[]> Properties = new();

    public static byte[] Serialize<T>(T value)
    {
        var buffer = new LimitedBuffer();
        using (var writer = new Utf8JsonWriter(buffer)) JsonSerializer.Serialize(writer, value, Options);
        return buffer.Bytes;
    }

    public static T Deserialize<T>(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("RESULT_RECORD_RESOURCE_LIMIT");
        try
        {
            using var document = JsonDocument.Parse(bytes);
            TestCaseSerializer.CheckDuplicateProperties(document.RootElement);
            RequireFields(document.RootElement, typeof(T));
            var value = JsonSerializer.Deserialize<T>(bytes.Span, Options) ?? throw new InvalidDataException("RESULT_JSON_INVALID");
            return value switch
            {
                ProtocolAssertionResult result => (T)(object)(result with { Preconditions = Array.AsReadOnly(result.Preconditions.ToArray()) }),
                ProtocolResultCompletion completion => (T)(object)(completion with { Summary = DetachSummary(completion.Summary) }),
                _ => value
            };
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        { throw new InvalidDataException("RESULT_JSON_INVALID", exception); }
    }

    private static ProtocolRunSummary DetachSummary(ProtocolRunSummary summary) => summary with
    {
        Rules = Array.AsReadOnly(summary.Rules.ToArray()), InputIssues = Array.AsReadOnly(summary.InputIssues.ToArray()),
        Parameters = Array.AsReadOnly(summary.Parameters.ToArray()), InputFiles = Array.AsReadOnly(summary.InputFiles.ToArray())
    };

    private static void RequireFields(JsonElement element, Type type, NullabilityInfo? nullability = null)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            if (Nullable.GetUnderlyingType(type) is null && nullability?.ReadState != NullabilityState.Nullable)
                throw new InvalidDataException("RESULT_JSON_NULL_INVALID");
            return;
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (element.ValueKind == JsonValueKind.Object)
        {
            var properties = Properties.GetOrAdd(type, t =>
            {
                var context = new NullabilityInfoContext();
                return t.GetProperties().Where(p => p.SetMethod is not null).Select(p => (p, context.Create(p))).ToArray();
            });
            foreach (var (property, info) in properties)
            {
                if (!element.TryGetProperty(property.Name, out var value))
                {
                    // Source identity is additive V1 metadata; existing evidence fields remain strictly required.
                    if (property.Name == nameof(ProtocolRunSummary.SourceCase) && (type == typeof(ProtocolRunSummary) || type == typeof(ProtocolResultHeader))) continue;
                    if (type == typeof(ProtocolEvidenceSource) && property.Name == nameof(ProtocolEvidenceSource.Online)) continue;
                    if (type == typeof(ProtocolRunSummary) && property.Name == nameof(ProtocolRunSummary.Online)) continue;
                    if (type == typeof(ProtocolRunSummary) && property.Name == nameof(ProtocolRunSummary.Timing)) continue;
                    if (type == typeof(ProtocolRunSummary) && property.Name == nameof(ProtocolRunSummary.Environment)) continue;
                    if (type == typeof(ProtocolRunSummary) && property.Name == nameof(ProtocolRunSummary.Coverage)) continue;
                    if (type == typeof(ProtocolInputFileEvidence) && property.Name == nameof(ProtocolInputFileEvidence.ByteLength)) continue;
                    throw new InvalidDataException("RESULT_JSON_FIELD_REQUIRED");
                }
                RequireFields(value, property.PropertyType, info);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var itemType = type.IsArray ? type.GetElementType() : type.GetInterfaces().Append(type)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            var itemNullability = nullability?.ElementType ?? nullability?.GenericTypeArguments.FirstOrDefault();
            if (itemType is not null) foreach (var value in element.EnumerateArray()) RequireFields(value, itemType, itemNullability);
        }
    }

    private sealed class LimitedBuffer : IBufferWriter<byte>
    {
        private byte[] buffer = new byte[4096];
        private int written;
        private const int MaximumAllocation = MaximumBytes * 3 + 4096;
        public byte[] Bytes => buffer.AsSpan(0, written).ToArray();
        public void Advance(int count)
        {
            if (count < 0 || count > MaximumBytes - written) throw new InvalidDataException("RESULT_RECORD_RESOURCE_LIMIT");
            written += count;
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            // UTF-8 encoding may request three bytes per character before it knows the actual size.
            var required = Math.Max(sizeHint, 1);
            if (required > MaximumAllocation - written) throw new InvalidDataException("RESULT_RECORD_RESOURCE_LIMIT");
            if (buffer.Length - written < required)
                Array.Resize(ref buffer, Math.Min(MaximumAllocation, Math.Max(buffer.Length * 2, written + required)));
            return buffer.AsMemory(written);
        }
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }
}
