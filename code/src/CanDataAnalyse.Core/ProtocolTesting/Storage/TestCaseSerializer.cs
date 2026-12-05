using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public static class TestCaseSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new ExactDecimalConverter(), new SemanticCodeConverterFactory() }
    };
    private static readonly JsonSerializerOptions InjectionOptions = new(Options)
        { Converters = { new ExactDoubleConverter() } };

    public static byte[] Serialize(TestCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!SupportedVersion(definition.FormatVersion))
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
            if (!SupportedVersion(number))
                throw new InvalidDataException("TEST_FORMAT_VERSION_UNSUPPORTED");
            CheckDuplicateProperties(root);
            if (number == TestCaseDefinition.InjectionFormatVersion && root.TryGetProperty("InjectionSuite", out var suite) &&
                suite.ValueKind == JsonValueKind.Object && suite.TryGetProperty("Tests", out var tests) && tests.ValueKind == JsonValueKind.Array &&
                tests.EnumerateArray().Any(test => test.ValueKind == JsonValueKind.Object && test.TryGetProperty("Response", out _)))
                throw new InvalidDataException("TEST_INJECTION_RESPONSE_FORMAT_CONFLICT");
            var definition = JsonSerializer.Deserialize<TestCaseDefinition>(bytes,
                number == TestCaseDefinition.InjectionFormatVersion ? InjectionOptions : Options)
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

    public static bool TryParseExactDecimal(string text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 128) return false;
        try { value = JsonSerializer.Deserialize<decimal>(text, Options); return true; }
        catch (JsonException) { return false; }
    }

    private static bool SupportedVersion(int version) => version is
        TestCaseDefinition.CurrentFormatVersion or TestCaseDefinition.InjectionFormatVersion;

    public static byte[] ConvertLegacyInjectionCase(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
        try
        {
            using var document = JsonDocument.Parse(bytes.ToArray());
            CheckDuplicateProperties(document.RootElement);
            if (JsonNode.Parse(bytes) is not JsonObject root ||
                root["FormatVersion"]?.GetValue<int>() != 2 || root["InjectionSuite"]?["Tests"] is not JsonArray tests)
                throw new InvalidDataException("TEST_LEGACY_INJECTION_FORMAT_REQUIRED");
            var suiteId = root["Id"]!.GetValue<Guid>();
            root["FormatVersion"] = TestCaseDefinition.InjectionFormatVersion;
            foreach (var node in tests)
            {
                if (node is not JsonObject test || test.ContainsKey("Responses"))
                    throw new InvalidDataException("TEST_INJECTION_RESPONSE_FORMAT_CONFLICT");
                var responses = new JsonArray();
                if (test.Remove("Response", out var response) && response is not null)
                {
                    if (response is not JsonObject legacy || legacy.ContainsKey("Id"))
                        throw new InvalidDataException("TEST_INJECTION_RESPONSE_FORMAT_CONFLICT");
                    var testId = test["Id"]!.GetValue<Guid>();
                    var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"CDA:response:v2:{suiteId:N}:{testId:N}"));
                    legacy["Id"] = new Guid(digest.AsSpan(0, 16));
                    responses.Add(legacy);
                }
                test["Responses"] = responses;
            }
            var converted = JsonSerializer.SerializeToUtf8Bytes(root, Options);
            _ = Deserialize(converted);
            return converted;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or FormatException or NullReferenceException)
        { throw new InvalidDataException("TEST_JSON_INVALID", error); }
    }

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

    private sealed class ExactDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var element = document.RootElement;
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out var value) ||
                Normalize(element.GetRawText()) is not { } original ||
                original != Normalize(value.ToString(CultureInfo.InvariantCulture)))
                throw new JsonException("The decimal value must be exactly representable without rounding.");
            return value;
        }

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }

    private sealed class ExactDoubleConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var element = document.RootElement;
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var value) || !double.IsFinite(value) ||
                Normalize(element.GetRawText()) is not { } original ||
                original != Normalize(value.ToString("R", CultureInfo.InvariantCulture)))
                throw new JsonException("The V2 numeric operand must survive a round trip without rounding.");
            return value;
        }

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }

    // JSON supplies the numeric grammar. Compare significant digits and powers to detect numeric rounding.
    private static (bool Negative, string Digits, long Power)? Normalize(string value)
    {
        var number = value.AsSpan();
        var negative = number[0] == '-';
        if (negative) number = number[1..];
        var exponentIndex = number.IndexOfAny('e', 'E');
        long exponent = 0;
        if (exponentIndex >= 0)
        {
            if (!long.TryParse(number[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent)) return null;
            number = number[..exponentIndex];
        }
        var point = number.IndexOf('.');
        var fractionLength = point < 0 ? 0 : number.Length - point - 1;
        var digits = number.ToString().Replace(".", "", StringComparison.Ordinal).TrimStart('0');
        if (digits.Length == 0) return (false, "0", 0);
        var significant = digits.TrimEnd('0');
        try { return (negative, significant, checked(exponent - fractionLength + digits.Length - significant.Length)); }
        catch (OverflowException) { return null; }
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
