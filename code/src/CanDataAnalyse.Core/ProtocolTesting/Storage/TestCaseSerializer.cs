using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public static class TestCaseSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new SemanticCodeConverterFactory() }
    };

    public static byte[] Serialize(TestCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.FormatVersion != TestCaseDefinition.CurrentFormatVersion)
            throw new InvalidDataException("TEST_FORMAT_VERSION_UNSUPPORTED");
        if (TestCaseStructure.GetError(definition) is { } error)
            throw new InvalidDataException($"TEST_STRUCTURE_INVALID: {error}");
        try
        {
            return JsonSerializer.SerializeToUtf8Bytes(definition, Options);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException("TEST_JSON_INVALID", exception);
        }
    }

    public static TestCaseDefinition Deserialize(ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
            using var json = JsonDocument.Parse(bytes.ToArray());
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("FormatVersion", out var version) ||
                !version.TryGetInt32(out var number))
                throw new InvalidDataException("TEST_FORMAT_VERSION_REQUIRED");
            if (number != TestCaseDefinition.CurrentFormatVersion)
                throw new InvalidDataException("TEST_FORMAT_VERSION_UNSUPPORTED");
            CheckDuplicateProperties(root);
            var definition = JsonSerializer.Deserialize<TestCaseDefinition>(bytes, Options)
                ?? throw new InvalidDataException("TEST_STRUCTURE_INVALID");
            if (TestCaseStructure.GetError(definition) is { } error)
                throw new InvalidDataException($"TEST_STRUCTURE_INVALID: {error}");
            return TestCaseSnapshot.Detach(definition);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("TEST_JSON_INVALID", exception);
        }
    }

    public static string ContentHash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static JsonSerializerOptions CreateResultOptions() => new(Options)
        { WriteIndented = false, IgnoreReadOnlyProperties = true };

    internal static void CheckDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException($"TEST_DUPLICATE_FIELD: {property.Name}");
                CheckDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) CheckDuplicateProperties(item);
        }
    }

    private sealed class SemanticCodeConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(SemanticCodeConverter<>).MakeGenericType(typeToConvert))!;
    }

    private sealed class SemanticCodeConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> Codes = Enum.GetValues<T>()
            .ToDictionary(value => value.ToString(), StringComparer.Ordinal);

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || !Codes.TryGetValue(reader.GetString()!, out var value))
                throw new JsonException($"Unknown semantic code for {typeof(T).Name}.");
            return value;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (!Enum.IsDefined(value)) throw new JsonException($"Unknown semantic code for {typeof(T).Name}.");
            writer.WriteStringValue(value.ToString());
        }
    }
}
